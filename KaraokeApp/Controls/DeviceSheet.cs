using KaraokeApp.Services;
using Microsoft.Maui.Controls.Shapes;

namespace KaraokeApp.Controls;

/// <summary>
/// Шторка «Устройство вывода» (как Spotify Connect / «Звук»): стеклянная, с ручкой, тянется за любое место,
/// два положения (среднее/полное), тянем вниз — сначала к среднему, потом закрывается.
/// Экраны внутри шторки: устройства → устройство (качество воспроизведения) → качество медиафайлов.
/// Все числа — настоящие: формат воспроизведения 44,1 кГц, 16 бит, стерео (кбит/с и ГБ/ч считаются из него).
/// </summary>
public sealed class DeviceSheet : ContentView
{
    // Формат, в котором плеер реально играет дорожки (см. StemPlayer: 44100 Гц, short, стерео)
    const int Rate = 44100, Bits = 16, Ch = 2;
    static double Kbps => Rate * Bits * Ch / 1000.0;              // 1411,2
    static double GbPerHour => Kbps * 1000 / 8 * 3600 / 1e9;       // ≈ 0,635 для одной дорожки-микса
    static string F(double v, int d) => v.ToString("F" + d, System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));

    static readonly Color Accent = Color.FromArgb("#FF3EA5");
    static readonly Color Dim = Color.FromArgb("#A9A9C0");

    readonly Grid root = new() { BackgroundColor = Color.FromArgb("#66000000"), SafeAreaEdges = SafeAreaEdges.None };
    readonly Border sheet;
    readonly Grid body = new();
    readonly List<View> screens = new();
    int screen;
    double H, openFull, openMid, closed;
    double startTy;
    bool shown;

#if IOS
    UIKit.UIViewController hostVc;
#endif

    /// <summary>Android: обычная модальная страница-обёртка (там она прозрачная). iOS — свой прозрачный системный контроллер, см. ShowAsync.</summary>
    sealed class Host : ContentPage
    {
        readonly DeviceSheet sh;
        public Host(DeviceSheet s) { sh = s; BackgroundColor = Colors.Transparent; Content = s; }
        protected override bool OnBackButtonPressed() => sh.HandleBack();
    }

    public static async Task ShowAsync()
    {
        try
        {
            var sh = new DeviceSheet();
#if IOS
            var win = Application.Current?.Windows.FirstOrDefault();
            var ctx = win?.Handler?.MauiContext;
            var top = UIKit.UIApplication.SharedApplication.ConnectedScenes.OfType<UIKit.UIWindowScene>()
                .SelectMany(w => w.Windows).FirstOrDefault(w => w.IsKeyWindow)?.RootViewController;
            while (top?.PresentedViewController != null) top = top.PresentedViewController;
            if (ctx == null || top == null) return;
            var native = Microsoft.Maui.Platform.ElementExtensions.ToPlatform(sh, ctx);
            var vc = new UIKit.UIViewController { ModalPresentationStyle = UIKit.UIModalPresentationStyle.OverFullScreen };
            vc.View.BackgroundColor = UIKit.UIColor.Clear;
            native.Frame = vc.View.Bounds;
            native.AutoresizingMask = UIKit.UIViewAutoresizing.FlexibleWidth | UIKit.UIViewAutoresizing.FlexibleHeight;
            vc.View.AddSubview(native);
            sh.hostVc = vc;
            top.PresentViewController(vc, false, null);
            await Task.CompletedTask;
#else
            SheetHost.Show(sh, () => sh.HandleBack());
            await Task.CompletedTask;
#endif
        }
        catch { }
    }

    DeviceSheet()
    {
        var dimTap = new TapGestureRecognizer();
        dimTap.Tapped += async (_, te) =>
        {
            try { var pt = te.GetPosition(root); if (pt != null && pt.Value.Y < H - H * 0.93 + sheet.TranslationY) await CloseAsync(); } catch { await CloseAsync(); }
        };
        root.GestureRecognizers.Add(dimTap);

        sheet = new Border
        {
            StyleId = DeviceInfo.Platform == DevicePlatform.iOS ? "glass" : null,
            VerticalOptions = LayoutOptions.End,
            BackgroundColor = DeviceInfo.Platform == DevicePlatform.iOS ? Color.FromArgb("#99140E22") : Color.FromArgb("#F01A1424"),
            Stroke = Color.FromArgb("#26FFFFFF"), StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(30, 30, 0, 0) },
            Padding = new Thickness(18, 10, 18, 100),   // нижняя часть шторки уходит ЗА край экрана (Margin -70), поэтому снизу нет зазора и скруглений
            Margin = new Thickness(0, 0, 0, -70),
            Content = new Grid
            {
                RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) },
                Children =
                {
                    new BoxView { Color = Color.FromArgb("#66FFFFFF"), CornerRadius = 3, WidthRequest = 40, HeightRequest = 5, HorizontalOptions = LayoutOptions.Center, Margin = new Thickness(0, 0, 0, 10) },
                }
            }
        };
        var g = (Grid)sheet.Content;
        g.Add(body, 0, 1);

        // нажатие по самой шторке не закрывает
        // жест на НЕПОДВИЖНОМ корне: у двигающейся шторки TotalY «плывёт» вместе с ней и тяга дёргается
        var pan = new PanGestureRecognizer();
        pan.PanUpdated += OnPan;
        root.GestureRecognizers.Add(pan);

        root.Add(sheet);
        Content = root;

        screens.Add(BuildMain());
        screens.Add(BuildDevice());
        screens.Add(BuildMedia());
        foreach (var s in screens) { s.IsVisible = false; body.Add(s); }
        screens[0].IsVisible = true;

        SizeChanged += (_, _) => Layout();
        root.SizeChanged += (_, _) => Layout();   // Android: у вида без страницы SizeChanged самого DeviceSheet не приходит — слушаем корневой Grid
    }

    // ---------- положения шторки ----------
    void Layout()
    {
        double h = root.Height > 0 ? root.Height : Height;
        if (h <= 0) return;
        if (Math.Abs(h - H) < 1 && shown) return;
        H = h;
#if ANDROID
        { double m = root.Width >= 600 ? 20 : 0; Dbg.Log("шторка", $"устройство: раскладка H={h:0} W={root.Width:0}"); sheet.Margin = new Thickness(m, 0, m, -70); }
#endif
        double sheetH = H * 0.93;
        sheet.HeightRequest = sheetH + 70;
        openFull = 0;
        openMid = sheetH - Math.Max(360, H * 0.52);
        closed = sheetH + 90;
        if (!shown)
        {
            shown = true;
            sheet.TranslationY = closed;
            root.Opacity = 0;
            Dispatcher.Dispatch(async () =>
            {
                await Task.Delay(30);
                _ = root.FadeTo(1, 300, Smooth);
                await sheet.TranslateTo(0, openMid, 520, Smooth);
            });
        }
    }

    /// <summary>Мягкое замедление в конце (как пружина iOS без отскока).</summary>
    static readonly Easing Smooth = new(t => 1 - Math.Pow(1 - t, 4));
    long lastTick; double lastY, vel;

    async void OnPan(object s, PanUpdatedEventArgs e)
    {
        switch (e.StatusType)
        {
            case GestureStatus.Started:
                startTy = sheet.TranslationY; vel = 0; lastY = e.TotalY; lastTick = Environment.TickCount64;
                sheet.AbortAnimation("TranslateTo");
                break;
            case GestureStatus.Running:
            {
                long now = Environment.TickCount64; double dt = Math.Max(1, now - lastTick);
                vel = 0.6 * vel + 0.4 * ((e.TotalY - lastY) / dt); lastTick = now; lastY = e.TotalY;
                double y = startTy + e.TotalY;
                // за верхним краем — лёгкое сопротивление вместо жёсткой стены
                if (y < openFull) y = openFull + (y - openFull) * 0.25;
                sheet.TranslationY = Math.Min(y, closed);
                root.Opacity = Math.Clamp(1 - Math.Max(0, sheet.TranslationY - openMid) / Math.Max(1, closed - openMid) * 0.8, 0.2, 1);
                break;
            }
            case GestureStatus.Completed:
            case GestureStatus.Canceled:
            {
                double ty = sheet.TranslationY;
                bool fastDown = vel > 0.9, fastUp = vel < -0.9;      // px/мс
                bool movedDown = ty > startTy + 8 || fastDown, movedUp = ty < startTy - 8 || fastUp;
                double target;
                if (movedUp) target = ty < openMid - 30 || startTy <= openMid || fastUp ? openFull : openMid;
                else if (movedDown)
                {
                    if (startTy <= openMid - 5) target = openMid;                         // с полного — сначала к среднему
                    else target = fastDown || ty > openMid + (closed - openMid) * 0.3 ? closed : openMid; // со среднего — закрыть
                }
                else target = Math.Abs(ty - openFull) < Math.Abs(ty - openMid) ? openFull : openMid;
                if (target >= closed) { await CloseAsync(); return; }
                Haptic.Tap();
                _ = root.FadeTo(1, 200, Smooth);
                uint ms = (uint)Math.Clamp(Math.Abs(ty - target) * 1.4 + 260, 300, 560);
                await sheet.TranslateTo(0, target, ms, Smooth);
                break;
            }
        }
    }

    async Task CloseAsync()
    {
        try
        {
            _ = root.FadeTo(0, 340, Easing.CubicIn);
            await sheet.TranslateTo(0, closed, 380, new Easing(t => t * t * (3 - 2 * t)));
#if IOS
            hostVc?.DismissViewController(false, null); hostVc = null;
#else
            SheetHost.Hide();
#endif
        }
        catch { }
    }

    public bool HandleBack()
    {
        if (screen > 0) { Go(screen == 2 && prevScreen == 0 ? 0 : screen - 1); return true; }
        _ = CloseAsync();
        return true;
    }

    int prevScreen;
    void Go(int to)
    {
        Haptic.Tap();
        prevScreen = screen;
        screen = to;
        for (int i = 0; i < screens.Count; i++) screens[i].IsVisible = i == to;
        if (to == 2) screens[2] = RebuildMedia();
        // плавное появление нового экрана: лёгкий сдвиг в сторону перехода + проявление
        var v = screens[to];
        v.Opacity = 0; v.TranslationX = to > prevScreen ? 28 : -28;
        _ = v.FadeTo(1, 280, Smooth);
        _ = v.TranslateTo(0, 0, 360, Smooth);
    }

    // ---------- вспомогательное ----------
    static Label Txt(string t, double size, bool bold = false, Color c = null, LineBreakMode lb = LineBreakMode.TailTruncation) =>
        new() { Text = t, FontSize = size, FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None, TextColor = c ?? Colors.White, LineBreakMode = lb };

    static Border Card(View content, double pad = 16, double radius = 20, bool accent = false) => new()
    {
        BackgroundColor = accent ? Accent.WithAlpha(0.14f) : Color.FromArgb("#26FFFFFF"),
        Stroke = accent ? Accent : Colors.Transparent, StrokeThickness = accent ? 1.2 : 0,
        StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(radius) },
        Padding = pad, Content = content
    };

    /// <summary>Значок устройства: на iPhone — системные SF Symbols по типу вывода, иначе общий значок.</summary>
    static View DeviceIcon(OutputRoute.Device d, double size = 30)
    {
        string kind = (d?.Kind ?? "").ToLowerInvariant();
        string name = "iphone";
        if (d != null && !d.Phone)
        {
            if (kind.Contains("airpods")) name = "airpods";
            else if (kind.Contains("car")) name = "car";
            else if (kind.Contains("hdmi")) name = "tv";
            else if (kind.Contains("airplay")) name = "hifispeaker";
            else name = "headphones";
        }
        if (DeviceInfo.Platform == DevicePlatform.iOS)
            return new Image { StyleId = "sf:" + name + "|FF3EA5", WidthRequest = size, HeightRequest = size, VerticalOptions = LayoutOptions.Center, Aspect = Aspect.AspectFit };
        return new Image { Source = "i_devices.png", WidthRequest = size, HeightRequest = size, VerticalOptions = LayoutOptions.Center };
    }

    static string PhoneTitle => DeviceInfo.Platform == DevicePlatform.iOS ? "Этот iPhone" : "Этот телефон";

    static (OutputRoute.Device cur, List<OutputRoute.Device> others) Devices()
    {
        List<OutputRoute.Device> all;
        try { all = OutputRoute.List(Playback.Player?.RoutedId ?? 0); } catch { all = new(); }
        var cur = all.FirstOrDefault(x => x.Active) ?? new OutputRoute.Device { Id = 0, Name = PhoneTitle, Kind = "", Phone = true, Active = true };
        return (cur, all.Where(x => x != cur).ToList());
    }

    View Header(string title, bool back)
    {
        var gr = new Grid { ColumnDefinitions = { new ColumnDefinition(44), new ColumnDefinition(GridLength.Star), new ColumnDefinition(44) }, Margin = new Thickness(0, 0, 0, 12) };
        if (back)
        {
            var b = new ImageButton { Source = "i_chevron.png", WidthRequest = 40, HeightRequest = 40, Padding = 8, BackgroundColor = Colors.Transparent };
            b.Clicked += (_, _) => Go(screen == 2 && prevScreen == 0 ? 0 : screen - 1);
            gr.Add(b, 0);
        }
        var t = Txt(title, 18, true); t.HorizontalOptions = LayoutOptions.Center; t.VerticalOptions = LayoutOptions.Center;
        gr.Add(t, 1);
        return gr;
    }

    /// <summary>Заголовок экрана остаётся ВНЕ прокрутки: за него (как и за ручку) шторку можно тянуть вниз/вверх; прокручивается только список.</summary>
    static View Wrap(VerticalStackLayout st)
    {
        var hdr = (View)st[0];
        st.RemoveAt(0);
        var g = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) } };
        g.Add(hdr, 0, 0);
        g.Add(new ScrollView { Content = st, VerticalScrollBarVisibility = ScrollBarVisibility.Never }, 0, 1);
        return g;
    }

    string Mode => Playback.ModeName;

    // ---------- экран 1: устройства ----------
    View BuildMain()
    {
        var (cur, others) = Devices();
        string curName = cur.Phone ? PhoneTitle : cur.Name;

        var st = new VerticalStackLayout { Spacing = 12 };
        st.Add(Header("Выберите устройство", false));

        var curRow = new Grid { ColumnDefinitions = { new ColumnDefinition(44), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, ColumnSpacing = 12 };
        curRow.Add(DeviceIcon(cur, 32), 0);
        var tx = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        tx.Add(Txt(curName, 18, true, Accent));
        tx.Add(Txt($"Играет сейчас · без сжатия, {F(Kbps, 0)} кбит/с", 13, false, Dim));
        curRow.Add(tx, 1);
        curRow.Add(Txt("›", 28, false, Accent), 2);
        var curCard = Card(curRow, 16, 22, true);
        var tap = new TapGestureRecognizer(); tap.Tapped += (_, _) => { screens[1] = RebuildDevice(); Go(1); };
        curCard.GestureRecognizers.Add(tap);
        st.Add(curCard);

        if (others.Count > 0)
        {
            st.Add(Txt("Другие устройства", 14, true, Dim));
            foreach (var d in others)
            {
                var dev = d;
                var row = new Grid { ColumnDefinitions = { new ColumnDefinition(40), new ColumnDefinition(GridLength.Star) }, ColumnSpacing = 12 };
                row.Add(DeviceIcon(dev, 26), 0);
                var t2 = new VerticalStackLayout { Spacing = 1, VerticalOptions = LayoutOptions.Center };
                t2.Add(Txt(dev.Name, 16, true));
                t2.Add(Txt(dev.Kind, 12, false, Dim));
                row.Add(t2, 1);
                var c = Card(row, 12, 18);
                var tp = new TapGestureRecognizer();
                tp.Tapped += async (_, _) =>
                {
                    Haptic.Press();
                    OutputRoute.PreferredId = dev.Id;
                    Playback.Player?.ReapplyOutput();
                    await Task.Delay(300);
                    Rebuild();
                };
                c.GestureRecognizers.Add(tp);
                st.Add(c);
            }
        }

        // нижние кнопки
        var btns = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) }, ColumnSpacing = 10, Margin = new Thickness(0, 6, 0, 0) };
        var bt = Card(new Label { Text = DeviceInfo.Platform == DevicePlatform.iOS ? "Bluetooth и AirPlay" : "Bluetooth и устройства", FontSize = 14, FontAttributes = FontAttributes.Bold, TextColor = Colors.White, HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center }, 14, 22);
        var tb = new TapGestureRecognizer(); tb.Tapped += (_, _) => { Haptic.Tap(); OutputRoute.OpenSystemPicker(); };
        bt.GestureRecognizers.Add(tb);
        btns.Add(bt, 0);
        var ql = Card(new Label { Text = "Качество", FontSize = 14, FontAttributes = FontAttributes.Bold, TextColor = Colors.White, HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center }, 14, 22);
        var tq = new TapGestureRecognizer(); tq.Tapped += (_, _) => Go(2);
        ql.GestureRecognizers.Add(tq);
        btns.Add(ql, 1);
        st.Add(btns);

        return Wrap(st);
    }

    void Rebuild()
    {
        bool vis = screens[0].IsVisible;
        body.Remove(screens[0]);
        screens[0] = BuildMain(); screens[0].IsVisible = vis; body.Add(screens[0]);
    }

    // ---------- экран 2: устройство и качество воспроизведения ----------
    View RebuildDevice()
    {
        body.Remove(screens[1]);
        var v = BuildDevice(); v.IsVisible = false; body.Add(v); return v;
    }

    View BuildDevice()
    {
        var (cur, _) = Devices();
        var st = new VerticalStackLayout { Spacing = 12 };
        st.Add(Header(cur.Phone ? (DeviceInfo.Platform == DevicePlatform.iOS ? "iPhone" : PhoneTitle) : cur.Name, true));

        var a = new VerticalStackLayout { Spacing = 4 };
        a.Add(Txt("Качество воспроизведения", 13, false, Dim));
        a.Add(Txt("Без потерь (PCM)", 20, true));
        a.Add(Txt($"{F(Kbps, 0)} кбит/с · ≈ {F(GbPerHour, 2)} ГБ/ч", 14, false, Dim));
        st.Add(Card(a, 16, 22));

        var b = new VerticalStackLayout { Spacing = 4 };
        b.Add(Txt("Максимальное доступное качество трека", 13, false, Dim));
        b.Add(Txt("Без сжатия", 18, true));
        b.Add(Txt($"{F(Rate / 1000.0, 1)} кГц · {Bits} бит · стерео — так записаны дорожки после обработки", 13, false, Dim, LineBreakMode.WordWrap));
        st.Add(Card(b, 16, 22));

        var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        row.Add(Txt("⚙  Изменить качество звука", 16, true), 0);
        row.Add(Txt("›", 26, false, Accent), 1);
        var c = Card(row, 16, 22);
        var tp = new TapGestureRecognizer(); tp.Tapped += (_, _) => Go(2);
        c.GestureRecognizers.Add(tp);
        st.Add(c);
        return Wrap(st);
    }

    // ---------- экран 3: качество медиафайлов ----------
    View RebuildMedia()
    {
        body.Remove(screens[2]);
        var v = BuildMedia(); v.IsVisible = true; body.Add(v); return v;
    }

    View BuildMedia()
    {
        var st = new VerticalStackLayout { Spacing = 8 };
        st.Add(Header("Качество медиафайлов", true));
        st.Add(Txt("Это качество обработки трека нейросетями. Играет музыка всегда без сжатия.", 13, false, Dim, LineBreakMode.WordWrap));
        string curQ = string.IsNullOrEmpty(Prefs.Quality) ? "auto" : Prefs.Quality;
        foreach (var (key, title, desc) in Prefs.Qualities)
        {
            var k = key;
            var col = new VerticalStackLayout { Spacing = 2 };
            col.Add(Txt(title, 17, true));
            col.Add(Txt(desc, 12, false, Dim, LineBreakMode.WordWrap));
            var g = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(28) } };
            g.Add(col, 0);
            if (k == curQ) g.Add(new Label { Text = "✓", FontSize = 22, FontAttributes = FontAttributes.Bold, TextColor = Accent, VerticalOptions = LayoutOptions.Center }, 1);
            var c = Card(g, 14, 18, k == curQ);
            var tp = new TapGestureRecognizer();
            tp.Tapped += (_, _) => { Haptic.Tap(); Prefs.Quality = k; screens[2] = RebuildMedia(); };
            c.GestureRecognizers.Add(tp);
            st.Add(c);
        }
        return Wrap(st);
    }
}
