using KaraokeApp.Services;

namespace KaraokeApp.Pages;

/// <summary>Окно ассистента «Каратель»: чат, быстрые подсказки, выполнение команд из белого списка.</summary>
public partial class KaratelPage : ContentPage
{
    static bool open, reopen, hooked;
    public static bool IsOpen => open;
    static bool autoVoice; static string preText;
    bool voiceActive;
    bool busy;
    Label typing;
    CancellationTokenSource cardCts;

#if IOS
    static UIKit.UIViewController sheetVc;
    sealed class SheetDel : UIKit.UIAdaptivePresentationControllerDelegate
    {
        public override void DidDismiss(UIKit.UIPresentationController presentationController) { open = false; sheetVc = null; try { VoiceInput.Stop(); KaratelVoice.Stop(); } catch { } Dbg.Log("каратель", "шторка закрыта"); }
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
    public static async Task ShowAsync(bool voice = false, string pre = null)
    {
        if (open) return;
        open = true;
        autoVoice = voice; preText = pre;
        Dbg.Log("каратель", "открываю чат" + (voice ? " (голосовой режим)" : ""));
        var swOpen = System.Diagnostics.Stopwatch.StartNew();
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
            var vc = new UIKit.UIViewController { ModalPresentationStyle = UIKit.UIModalPresentationStyle.OverFullScreen };
            vc.OverrideUserInterfaceStyle = UIKit.UIUserInterfaceStyle.Dark;
            vc.View.BackgroundColor = UIKit.UIColor.Clear;
            native.Frame = vc.View.Bounds;
            native.AutoresizingMask = UIKit.UIViewAutoresizing.FlexibleWidth | UIKit.UIViewAutoresizing.FlexibleHeight;
            vc.View.AddSubview(native);
            sheetVc = vc;
            await top.PresentViewControllerAsync(vc, false);
            Dbg.Log("каратель", $"окно чата показано за {swOpen.ElapsedMilliseconds} мс");   // выезд делаем сами — плавный и одинаковый с шторкой устройства
#else
            // Android: показываем СОДЕРЖИМОЕ страницы, а не саму страницу — у страницы свой непрозрачный фон (чёрный экран под шторкой)
            var pageContent = page.Content; page.Content = null;
            // корневой вид без родителя не получает размер (SizeChanged не приходит → шторка оставалась за экраном) — кладём в контейнер, как у шторки устройства
            if (pageContent == null || !SheetHost.Show(new ContentView { Content = pageContent, BackgroundColor = Colors.Transparent }, () => { _ = page.CloseAsync(); return true; }, kb => page.OnKeyboard(kb))) { open = false; return; }
            Dbg.Log("шторка", "Каратель: Android — вид добавлен в окно");
            await Task.CompletedTask;
#endif
        }
        catch { open = false; }
    }

    // ---------- своя шторка: одинаково плавная на обеих платформах, заполняет низ экрана, тянется на полный и обратно ----------
    static readonly Easing Smooth = new(t => 1 - Math.Pow(1 - t, 4));
    Grid sRoot; Border sSheet; View sInner; BoxView sScrim;
    double sH, sFull, sMid, sClosed, sStart, sLastY, sVel; long sTick; bool sShown;

    // Android: страница без окна — у неё нет своего диспетчера (NRE → шторка не выезжала), берём от корня шторки / приложения
    IDispatcher Disp => sRoot?.Dispatcher ?? Application.Current?.Dispatcher ?? Dispatcher;

    void BuildSheet()
    {
        try
        {
            var inner = Content;
            sInner = inner;
            Content = null;   // освободить содержимое от страницы, прежде чем класть в обёртку
            BackgroundColor = Colors.Transparent;
            SafeAreaEdges = SafeAreaEdges.None;
#if ANDROID
            if (inner is Grid ig) ig.SafeAreaEdges = SafeAreaEdges.None;   // клавиатуру на Android считаем сами (OnKeyboard)
#else
            if (inner is Grid ig) ig.SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.None, SafeAreaRegions.None, SafeAreaRegions.None, SafeAreaRegions.SoftInput);
#endif
            var handle = new BoxView { Color = Color.FromArgb("#66FFFFFF"), CornerRadius = 3, WidthRequest = 40, HeightRequest = 5, HorizontalOptions = LayoutOptions.Center, Margin = new Thickness(0, 0, 0, 2) };
            var col = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) } };
            var htap = new TapGestureRecognizer();
            htap.Tapped += async (_, _) => { try { await AnimateY(sSheet.TranslationY > sFull + 20 ? sFull : sMid, 420, Smooth); } catch { } };
            handle.GestureRecognizers.Add(htap);
            handle.HeightRequest = 5; handle.Margin = new Thickness(0, 4, 0, 8);
            col.Add(handle, 0, 0);
            col.Add(inner, 0, 1);
            sSheet = new Border
            {
                StyleId = DeviceInfo.Platform == DevicePlatform.iOS ? "glass" : null,
                VerticalOptions = LayoutOptions.End,
                BackgroundColor = DeviceInfo.Platform == DevicePlatform.iOS ? Color.FromArgb("#D9140E22") : Color.FromArgb("#F20E0A1A"),
                Stroke = Color.FromArgb("#26FFFFFF"), StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(28, 28, 0, 0) },
                Padding = new Thickness(0, 10, 0, 80),      // низ шторки уходит за край экрана (Margin -70): снизу нет полосок и скруглений
                Margin = new Thickness(0, 0, 0, -70),
                Content = col
            };
            sRoot = new Grid { BackgroundColor = Color.FromArgb("#01000000"), SafeAreaEdges = SafeAreaEdges.None };
            sScrim = new BoxView { Color = Color.FromArgb("#66000000"), InputTransparent = true, Opacity = 0 };
            sRoot.Add(sScrim);   // затемнение отдельно: прозрачность стеклянной шторки не трогаем (дорого, рвёт кадры)
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, te) =>
            {
                try { var pt = te.GetPosition(sRoot); if (pt != null && pt.Value.Y < sH - sH * 0.93 + sSheet.TranslationY) await CloseAsync(); } catch { await CloseAsync(); }
            };
            sRoot.GestureRecognizers.Add(tap);
            var pan = new PanGestureRecognizer();
            pan.PanUpdated += OnSheetPan;
            sRoot.GestureRecognizers.Add(pan);   // на неподвижном корне, иначе координаты «плывут» вместе со шторкой
            sRoot.Add(sSheet);
            sSheet.TranslationY = 2500;   // до первой раскладки шторка уже за экраном и невидима (иначе на кадр появляется резко)
            sRoot.SizeChanged += (_, _) => LayoutSheet();
            Content = sRoot;
        }
        catch { }
    }

    // шторка сдвигается вниз целиком — поэтому низ содержимого (поле ввода) «уезжает» за экран; компенсируем нижним отступом, чтобы поле ввода было видно и на средней высоте
    void SetY(double y)
    {
        if (sSheet == null) return;
        sSheet.TranslationY = y;   // только сдвиг — без перераскладки чата на каждом кадре
    }

    Task AnimateY(double target, uint ms, Easing ease)
    {
        var tcs = new TaskCompletionSource<bool>();
        if (sSheet == null) { tcs.TrySetResult(true); return tcs.Task; }
        sSheet.AbortAnimation("KaraSheetY");
        double from = sSheet.TranslationY;
        if (sInner != null) sInner.Margin = new Thickness(0, 0, 0, Math.Clamp(target >= sClosed ? sMid : target, 0, Math.Max(0, sH * 0.93 - 260)));   // отступ меняем один раз, не на каждом кадре
        new Animation(v => SetY(v), from, target, ease).Commit(sSheet, "KaraSheetY", 16, ms, ease, (_, _) => tcs.TrySetResult(true));
        return tcs.Task;
    }

#if ANDROID
    double sKb, sPreKbY;
    /// <summary>Android: клавиатура показалась/спряталась. Шторка раскрывается на полную высоту и садится НАД клавиатурой (шапка остаётся видна); после — возвращается на прежнюю высоту.</summary>
    public async void OnKeyboard(double kb)
    {
        try
        {
            if (sSheet == null || !sShown || sH <= 0) return;
            if (Math.Abs(kb - sKb) < 2) return;
            bool was = sKb > 1; sKb = kb;
            double m = sRoot.Width >= 600 ? 20 : 0, sheetH = sH * 0.93;
            if (kb > 1)
            {
                if (!was) sPreKbY = sSheet.TranslationY >= sClosed ? sMid : sSheet.TranslationY;
                sSheet.Margin = new Thickness(m, 0, m, kb - 70);
                sSheet.HeightRequest = Math.Max(300, sheetH + 70 - kb);
                await AnimateY(sFull, 260, Smooth);
            }
            else
            {
                sSheet.Margin = new Thickness(m, 0, m, -70);
                sSheet.HeightRequest = sheetH + 70;
                await AnimateY(sPreKbY > 0 ? sPreKbY : sMid, 300, Smooth);
            }
            Dbg.Log("шторка", $"клавиатура {kb:0} dp, шторка {(kb > 1 ? "полная над клавиатурой" : "обратно")}");
        }
        catch { }
    }
#endif

    void LayoutSheet()
    {
        if (sRoot == null || sRoot.Height <= 0) return;
        double h = sRoot.Height;
        if (Math.Abs(h - sH) < 1 && sShown) return;
        sH = h;
        Dbg.Log("шторка", $"Каратель: раскладка H={h:0} W={sRoot.Width:0} показана={sShown}");
#if ANDROID
        { double m = sRoot.Width >= 600 ? 20 : 0; sSheet.Margin = new Thickness(m, 0, m, -70); }   // планшет: по бокам отступ, и на полной высоте тоже
#endif
        double sheetH = sH * 0.93;
        sSheet.HeightRequest = sheetH + 70;
        sFull = 0;
        sMid = sheetH - Math.Max(400, sH * 0.58);
        sClosed = sheetH + 90;
        if (!sShown)
        {
            sShown = true;
            SetY(sClosed);
            sScrim.Opacity = 0;
            Disp.Dispatch(async () =>
            {
                await Task.Delay(30);
                _ = sScrim.FadeTo(1, 300, Smooth);
                await AnimateY(sMid, 520, Smooth);
            });
        }
    }

    async void OnSheetPan(object s, PanUpdatedEventArgs e)
    {
        if (sSheet == null) return;
        switch (e.StatusType)
        {
            case GestureStatus.Started:
                sStart = sSheet.TranslationY; sVel = 0; sLastY = e.TotalY; sTick = Environment.TickCount64;
                sSheet.AbortAnimation("KaraSheetY");
                break;
            case GestureStatus.Running:
            {
                // длинный чат прокручен — не тянем шторку (тянем только когда чат в самом верху или шторка не на полной высоте)
                if (Scroll != null && Scroll.ScrollY > 4 && sSheet.TranslationY <= sFull + 1 && e.TotalY < 0) return;
                long now = Environment.TickCount64; double dt = Math.Max(1, now - sTick);
                sVel = 0.6 * sVel + 0.4 * ((e.TotalY - sLastY) / dt); sTick = now; sLastY = e.TotalY;
                double y = sStart + e.TotalY;
                if (y < sFull) y = sFull + (y - sFull) * 0.25;
                SetY(Math.Min(y, sClosed));
                sScrim.Opacity = Math.Clamp(1 - Math.Max(0, sSheet.TranslationY - sMid) / Math.Max(1, sClosed - sMid) * 0.8, 0.2, 1);
                break;
            }
            case GestureStatus.Completed:
            case GestureStatus.Canceled:
            {
                double ty = sSheet.TranslationY;
                bool fastDown = sVel > 0.9, fastUp = sVel < -0.9;
                bool movedDown = ty > sStart + 8 || fastDown, movedUp = ty < sStart - 8 || fastUp;
                double target;
                if (movedUp) target = ty < sMid - 30 || sStart <= sMid || fastUp ? sFull : sMid;
                else if (movedDown)
                {
                    if (sStart <= sMid - 5) target = sMid;                                   // с полного — сначала к среднему
                    else target = fastDown || ty > sMid + (sClosed - sMid) * 0.3 ? sClosed : sMid;
                }
                else target = Math.Abs(ty - sFull) < Math.Abs(ty - sMid) ? sFull : sMid;
                Dbg.Log("шторка", $"жест: старт {sStart:0}, конец {ty:0}, скорость {sVel:0.00}, цель {target:0} (полная {sFull:0}, средняя {sMid:0}, закрыта {sClosed:0})");
                if (target >= sClosed) { await CloseAsync(); return; }
                Haptic.Tap();
                _ = sScrim.FadeTo(1, 200, Smooth);
                uint ms = (uint)Math.Clamp(Math.Abs(ty - target) * 1.4 + 260, 300, 560);
                await AnimateY(target, ms, Smooth);
                break;
            }
        }
    }

    async Task SlideOutAsync()
    {
        if (sSheet == null || !sShown) return;
        _ = sScrim.FadeTo(0, 340, Easing.CubicIn);
        await AnimateY(sClosed, 380, new Easing(t => t * t * (3 - 2 * t)));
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
        BuildSheet();
        (sRoot as VisualElement ?? this).Loaded += (_, _) =>
        {
            if (autoVoice) { var pre = preText; autoVoice = false; preText = null; _ = StartVoiceAsync(pre); }
        };
        foreach (var c in new[] { "Найди популярный трек", "Что нового в приложении?", "Как сделать резервную копию?", "Включи следующий" })
        {
            var b = new Button { Text = c, FontSize = 13, TextColor = Colors.White, BackgroundColor = Color.FromArgb("#241B3D"), CornerRadius = 16, Padding = new Thickness(14, 0), HeightRequest = 34 };
            var cc = c;
            b.Clicked += (_, _) => { Haptic.Tap(); _ = SendAsync(cc, KaratelVoice.Mode == "always"); };
            Chips.Add(b);
        }
    }

    

    void AddBubble(string text, bool mine)
    {
        var lbl = new Label { Text = text, TextColor = Colors.White, FontSize = 15 };
        View content = lbl;
        if (!mine && text.IndexOf("LocalEX", StringComparison.Ordinal) >= 0)
        {
            // название мессенджера — отдельная нажимаемая строка под текстом (составной текст со ссылкой внутри слова на iOS вешал раскладку)
            var link = new Label { Text = "LocalEX · localexx.ru ›", TextColor = Color.FromArgb("#FF3EA5"), FontSize = 14, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 6, 0, 0) };
            link.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => { _ = Launcher.OpenAsync("https://localexx.ru"); }) });
            var st = new VerticalStackLayout { Spacing = 0 };
            st.Add(lbl); st.Add(link);
            content = st;
        }
        var b = new Border
        {
            Content = content,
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
            Content = new Image { Source = (c.CoverUrl ?? "").StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? c.CoverUrl : null, Aspect = Aspect.AspectFill }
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

    void OnSend(object sender, EventArgs e) => _ = SendAsync(Input.Text, KaratelVoice.Mode == "always");

    /// <summary>Отправить вопрос. speak — озвучить ответ; waitSpeech — дождаться конца озвучки (голосовой режим делает это сам). Возвращает ответ (null — занят).</summary>
    async Task<Karatel.Answer> SendAsync(string text, bool speak = false)
    {
        text = (text ?? "").Trim();
        if (busy || text.Length == 0) return null;
        busy = true;
        Input.Text = "";
        AddBubble(text, true);
        bool quick = Karatel.MatchLocal(text) != null;
        typing = new Label { Text = "Каратель печатает…", TextColor = Color.FromArgb("#9A93B5"), FontSize = 13 };
        if (!quick) { Chat.Add(typing); _ = ScrollDown(); }
        var ans = await Karatel.AskAsync(text);
        if (ans.Local)
        {
            // простая команда: сразу делаем, чат остаётся открытым, ответ короткий
            AddBubble(ans.Reply, false);
            _ = ScrollDown();
            busy = false;
            bool hasPlay = ans.Actions.Any(a => a.Type == "play_track");
            bool willSpeak = KaratelVoice.Mode != "off" && (speak || KaratelVoice.Mode == "always" || voiceActive);
            spokeInSend = false;
            // сначала говорит «Включаю…», потом начинается трек
            if (hasPlay && willSpeak) { try { await KaratelVoice.SpeakAsync(ans.Reply); spokeInSend = true; } catch { } }
            if (ans.Actions.Count > 0) { try { await Karatel.RunAsync(ans.Actions); } catch { } }
            if (!spokeInSend && (speak || KaratelVoice.Mode == "always") && !voiceActive) _ = KaratelVoice.SpeakAsync(ans.Reply);
            return ans;
        }
        AddBubble(ans.Reply, false);
        var sug = ans.Actions.Where(a => a.Type == "suggest_track").ToList();
        var rest = ans.Actions.Where(a => a.Type != "suggest_track" && !(a.Type == "play_track" && Karatel.ResolveTrack(a.Name) == null)).ToList();   // play_track без найденного трека чат не закрывает
        bool playRest = rest.Any(a => a.Type == "play_track");
        if (speak && !voiceActive && !playRest) _ = KaratelVoice.SpeakAsync(ans.Reply);
        if (sug.Count > 0) await AddSuggestionsAsync(sug);
        Chat.Remove(typing);
        busy = false;
        // карточки трека чат не закрывают; остальные команды (открыть раздел, включить, поиск) — как раньше
        if (rest.Count > 0)
        {
            Closing = true;
            if (voiceActive || (playRest && speak && KaratelVoice.Mode != "off")) { try { await KaratelVoice.SpeakAsync(ans.Reply); spokeInSend = playRest; } catch { } }
            else await Task.Delay(600);
            await CloseAsync();
            await Karatel.RunAsync(rest);
        }
        return ans;
    }

    bool Closing;
    bool spokeInSend;

    // ---------- история чатов ----------
    void OnNewChat(object s, EventArgs e)
    {
        Haptic.Tap();
        VoiceInput.Stop(); KaratelVoice.Stop();
        Karatel.NewChat();
        Chat.Children.Clear();
        AddBubble("Новый чат. Что делаем? 😎", false);
    }

    void OnHistory(object s, EventArgs e)
    {
        Haptic.Tap();
        HistoryList.Children.Clear();
        var list = Karatel.Chats;
        if (list.Count == 0) HistoryList.Add(new Label { Text = "Пока нет сохранённых чатов.", TextColor = Color.FromArgb("#9A93B5"), FontSize = 14 });
        foreach (var c in list)
        {
            var chat = c;
            var g = new Grid { ColumnDefinitions = new ColumnDefinitionCollection(new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)), Padding = new Thickness(14, 10), ColumnSpacing = 8 };
            var t = new VerticalStackLayout { Spacing = 2 };
            t.Add(new Label { Text = chat.Title, TextColor = Colors.White, FontSize = 15, LineBreakMode = LineBreakMode.TailTruncation });
            t.Add(new Label { Text = chat.Updated.ToString("dd.MM HH:mm") + " · " + chat.Msgs.Count + " сообщ.", TextColor = Color.FromArgb("#9A93B5"), FontSize = 12 });
            g.Add(t, 0, 0);
            var del = new Button { Text = "🗑", FontSize = 15, BackgroundColor = Color.FromArgb("#241B3D"), TextColor = Colors.White, CornerRadius = 16, WidthRequest = 36, HeightRequest = 32, Padding = 0 };
            del.Clicked += (_, _) => { Haptic.Tap(); Karatel.DeleteChat(chat.Id); OnHistory(null, null); };
            g.Add(del, 1, 0);
            var card = new Border { Content = g, StrokeThickness = 1, Stroke = Color.FromArgb("#2A2046"), BackgroundColor = Color.FromArgb("#150F26"), StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(16) } };
            var tp = new TapGestureRecognizer();
            tp.Tapped += (_, _) =>
            {
                Haptic.Tap();
                VoiceInput.Stop(); KaratelVoice.Stop();
                Karatel.OpenChat(chat.Id);
                Chat.Children.Clear();
                foreach (var m in Karatel.History) { AddBubble(m.Text, m.Role == "user"); }
                HistoryLayer.IsVisible = false;
            };
            card.GestureRecognizers.Add(tp);
            HistoryList.Add(card);
        }
        HistoryLayer.IsVisible = true;
    }

    void OnHistoryClose(object s, EventArgs e) { Haptic.Tap(); HistoryLayer.IsVisible = false; }

    async void OnSettings(object s, EventArgs e)
    {
        Haptic.Tap();
        await CloseAsync();
        await Task.Delay(300);
        try { await Shell.Current.GoToAsync("karatel-settings"); } catch { }
    }

    IDispatcherTimer levelTimer;

    void OnVoiceClose(object sender, EventArgs e)
    {
        Haptic.Tap();
        voiceActive = false;
        VoiceInput.Stop(); KaratelVoice.Stop();
    }

    async void OnMic(object sender, EventArgs e)
    {
        Haptic.Tap();
        if (VoiceInput.Listening || voiceActive) { OnVoiceClose(null, null); return; }
        if (busy) return;
        await StartVoiceAsync(null);
    }

    /// <summary>Голосовой разговор как у ChatGPT: слушаю → думаю → отвечаю вслух → снова слушаю. Если во время ответа начать говорить — он замолкает и слушает.</summary>
    async Task StartVoiceAsync(string first)
    {
        if (voiceActive) return;
        voiceActive = true;
        Dbg.Log("каратель", "голосовой режим: старт");
        VoiceLayer.IsVisible = true;
        VoiceText.Text = "";
        OrbFace.Mood = "listen"; VoicePhase.Text = "Слушаю…";
        double lv = 0;
        levelTimer = Disp.CreateTimer();
        levelTimer.Interval = TimeSpan.FromMilliseconds(33);
        levelTimer.Tick += (_, _) =>
        {
            double target = KaratelVoice.Speaking ? KaratelVoice.Level : VoiceInput.Level;
            lv += (target - lv) * (target > lv ? 0.35 : 0.15);   // вверх быстрее, вниз плавнее
            OrbFace.Level = lv;
        };
        levelTimer.Start();
        int empties = 0, rounds = 0;
        string lastReply = null;
        string said = first;
        try
        {
            while (voiceActive && !Closing)
            {
                if (++rounds > 60) { Dbg.Log("каратель", "голосовой режим: предел кругов, выхожу"); break; }
                if (string.IsNullOrWhiteSpace(said))
                {
                    OrbFace.Mood = "listen"; VoicePhase.Text = "Слушаю…";
                    said = await VoiceInput.ListenAsync(t => { Input.Text = t; VoiceText.Text = t; });
                    if (!voiceActive) break;
                    if (string.IsNullOrWhiteSpace(said))
                    {
                        if (++empties >= (Karatel.HasOffers ? 5 : 3)) { Dbg.Log("каратель", "голосовой режим: тишина, выхожу"); break; }
                        continue;
                    }
                }
                // услышал собственный ответ (эхо) — не отвечаем сам себе
                if (!string.IsNullOrWhiteSpace(lastReply) && !(Karatel.HasOffers && said.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 4))
                {
                    var hw = said.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    int ech = 0; var lrl = lastReply.ToLowerInvariant();
                    foreach (var w in hw) { var lw = w.ToLowerInvariant().Trim(',', '.', '!', '?'); if (lw.Length >= 3 && lrl.Contains(lw)) ech++; }
                    if (hw.Length >= 2 && ech * 2 >= hw.Length) { Dbg.Log("каратель", "эхо собственного ответа, игнорирую: «" + said + "»"); said = null; continue; }
                }
                empties = 0;
                VoiceText.Text = said;
                VoicePhase.Text = "Думаю…"; OrbFace.Mood = "think";
                string q = said; said = null;
                var ans = await SendAsync(q, false);
                if (ans == null || Closing || !voiceActive) break;
                if (Karatel.TrackStarted)
                {
                    // включили трек голосом: коротко говорим и выходим из голосового режима, чтобы музыка не вставала на паузу
                    Karatel.TrackStarted = false;
                    if (KaratelVoice.Mode != "off" && !spokeInSend) await KaratelVoice.SpeakAsync(ans.Reply);
                    spokeInSend = false;
                    break;
                }
                if (KaratelVoice.Mode == "off") continue;

                // отвечает вслух; параллельно слушаем: настоящие слова (не шум) — прерывают ответ
                VoicePhase.Text = "Каратель отвечает…"; OrbFace.Mood = "happy"; VoiceText.Text = ans.Reply;
                lastReply = ans.Reply;
                bool barged = false;
                var speakStart = DateTime.UtcNow;
                var speak = KaratelVoice.SpeakAsync(ans.Reply);
                string replyLow = (ans.Reply ?? "").ToLowerInvariant();
                bool noBarge = false;
#if ANDROID
                noBarge = true;   // на Android нет эхоподавления — микрофон слышит самого Карателя
#endif
                var listen = noBarge ? Task.FromResult<string>(null) : VoiceInput.ListenAsync(t =>
                {
                    if (barged || !KaratelVoice.Speaking || (DateTime.UtcNow - speakStart).TotalMilliseconds < 1500) return;
                    var words = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    // свои слова из ответа (эхо) не считаем перебиванием
                    int echo = 0;
                    foreach (var w in words) { var lw = w.ToLowerInvariant().Trim(',', '.', '!', '?'); if (lw.Length >= 3 && replyLow.Contains(lw)) echo++; }
                    if (echo * 3 >= words.Length) return;   // хотя бы треть слов совпала с его ответом — это эхо
                    if (words.Length >= 2 && t.Length >= 6)
                    {
                        barged = true;
                        Dbg.Log("каратель", "прерван голосом: «" + t + "»");
                        KaratelVoice.Stop();
                        MainThread.BeginInvokeOnMainThread(() => { VoicePhase.Text = "Стоп, слушаю тебя…"; OrbFace.Mood = "listen"; VoiceText.Text = t; });
                    }
                });
                await speak;
                if (!barged) { VoiceInput.Stop(); }
                string heard = await listen;
                if (barged && !string.IsNullOrWhiteSpace(heard)) said = heard;   // продолжаем с тем, что он сказал, перебив
                OrbFace.Mood = "idle";
            }
        }
        catch (Exception ex) { Dbg.Log("каратель", "голосовой режим: ошибка " + ex.Message); }
        finally
        {
            try { levelTimer?.Stop(); } catch { }
            OrbFace.Level = 0; OrbFace.Mood = "idle";
            voiceActive = false;
            VoiceLayer.IsVisible = false;
            Input.Text = "";
            Dbg.Log("каратель", "голосовой режим: конец");
        }
    }

    async Task CloseAsync()
    {
        voiceActive = false;
        VoiceInput.Stop(); KaratelVoice.Stop();
        open = false;
        try { await SlideOutAsync(); } catch { }
#if IOS
        try { var v = sheetVc; sheetVc = null; if (v != null) await v.DismissViewControllerAsync(false); } catch { }
#else
        SheetHost.Hide();
#endif
    }

    async void OnClose(object sender, EventArgs e) { Haptic.Tap(); await CloseAsync(); }
    protected override bool OnBackButtonPressed() { _ = CloseAsync(); return true; }
}
