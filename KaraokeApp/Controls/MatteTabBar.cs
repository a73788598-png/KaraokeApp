using KaraokeApp.Services;
using Microsoft.Maui.Controls.Shapes;

namespace KaraokeApp.Controls;

/// <summary>
/// Своя нижняя панель на матовом, почти непрозрачном стекле (как у Telegram): iPhone ниже iOS 26 и Android.
/// На iOS 26+ остаётся системная панель с жидким стеклом. Панель лежит поверх экрана (хост — Platforms/*/GlobalTabBar.cs),
/// выбранная вкладка — «таблетка», которая плавно переезжает; повторный тап по «Поиск» ставит курсор в поле.
/// </summary>
public sealed class MatteTabBar : ContentView
{
    public static readonly (string Route, string Title, string Icon)[] Tabs =
    {
        ("home", "Главная", "i_home"), ("charts", "Чарты", "i_charts"), ("search", "Поиск", "i_search"), ("library", "Медиатека", "i_library"),
    };

    public const double BarHeight = 60;
    static readonly Color Pink = Color.FromArgb("#FF3EA5");

    readonly Border pill;
    readonly Border shell;
    public static MatteTabBar Instance;
    readonly Image[] icons = new Image[4];
    readonly Label[] labels = new Label[4];
    readonly Grid[] cells = new Grid[4];
    double slot;
    int cur = -1;

    /// <summary>Цвет панели: «Тонированная (тёмная)» из Настроек — плотнее и темнее; иначе (на Android 12+) полупрозрачная с размытием.</summary>
    static Color BarColor()
    {
        bool tint = Microsoft.Maui.Storage.Preferences.Get("tint_bar", false);
        if (tint) return Color.FromArgb("#F5070310");
#if ANDROID
        return Color.FromArgb(global::KaraokeApp.BackdropBlur.Supported ? "#99140E22" : "#F0140E22");
#else
        return Color.FromArgb("#F0140E22");
#endif
    }

    /// <summary>Применить настройку «Нижняя панель» сразу.</summary>
    public static void ApplyTint() { try { var i = Instance; if (i?.shell != null) i.shell.BackgroundColor = BarColor(); } catch { } }

    public MatteTabBar()
    {
        HeightRequest = BarHeight;
        var root = new Grid { Padding = new Thickness(4) };
        pill = new Border
        {
            BackgroundColor = Color.FromArgb("#30FF3EA5"), StrokeThickness = 0, InputTransparent = true,
            HorizontalOptions = LayoutOptions.Start, StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(26) }
        };
        root.Add(pill);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitionCollection(new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star)) };
        for (int i = 0; i < 4; i++)
        {
            int idx = i;
            var img = new Image { Source = Tabs[i].Icon + ".png", WidthRequest = 24, HeightRequest = 24, HorizontalOptions = LayoutOptions.Center, Opacity = 0.62 };
            var lbl = new Label { Text = Tabs[i].Title, FontSize = 10, TextColor = Color.FromArgb("#A9A3C2"), HorizontalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.NoWrap };
            var st = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center, InputTransparent = true };
            st.Add(img); st.Add(lbl);
            var cell = new Grid { BackgroundColor = Colors.Transparent };
            cell.Add(st);
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) => await OnTap(idx);
            cell.GestureRecognizers.Add(tap);
            row.Add(cell, i, 0);
            icons[i] = img; labels[i] = lbl; cells[i] = cell;
        }
        root.Add(row);
        shell = new Border
        {
            Content = root, Padding = 0, StrokeThickness = 1, Stroke = Color.FromArgb("#2AFFFFFF"),
            BackgroundColor = BarColor(),
            StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(BarHeight / 2) }
        };
        Content = shell;
        Instance = this;
        SizeChanged += (_, _) => Layout(false);
        Refresh();
    }

    public View Cell(int i) => cells[Math.Clamp(i, 0, 3)];
    public int Current => cur;

    void Layout(bool animate)
    {
        if (Width <= 0) return;
        slot = (Width - 8) / 4.0;
        pill.WidthRequest = slot; pill.HeightRequest = Height - 8;
        MovePill(animate);
    }

    void MovePill(bool animate)
    {
#if ANDROID
        pill.IsVisible = false; return;   // на Android без «таблетки»: выбранная вкладка — розовая иконка и подпись
#endif
        if (cur < 0 || slot <= 0) { pill.IsVisible = false; return; }
        pill.IsVisible = true;
        double x = cur * slot;
        if (animate) _ = pill.TranslateTo(x, 0, 240, Easing.CubicOut);
        else { pill.AbortAnimation("TranslateTo"); pill.TranslationX = x; }
    }

    /// <summary>Какая вкладка сейчас выбрана (по Shell).</summary>
    public static int CurrentIndex()
    {
        try
        {
            var route = Shell.Current?.CurrentItem?.CurrentItem?.CurrentItem?.Route ?? "";
            for (int i = 0; i < Tabs.Length; i++) if (route.EndsWith(Tabs[i].Route, StringComparison.OrdinalIgnoreCase)) return i;
            var loc = Shell.Current?.CurrentState?.Location?.OriginalString ?? "";
            for (int i = 0; i < Tabs.Length; i++) if (loc.Contains(Tabs[i].Route)) return i;
        }
        catch { }
        return 0;
    }

    public void Refresh()
    {
        int idx = CurrentIndex();
        bool animate = cur >= 0 && idx != cur;
        cur = idx;
        for (int i = 0; i < 4; i++)
        {
            bool on = i == cur;
            icons[i].Source = Tabs[i].Icon + (on ? "_fill.png" : ".png");
            icons[i].Opacity = on ? 1 : 0.62;
            labels[i].TextColor = on ? Pink : Color.FromArgb("#A9A3C2");
        }
        Layout(animate);
    }

    /// <summary>Пока открыто меню долгого нажатия (и чуть после) нажатия по вкладкам игнорируются.</summary>
    public static long SuppressTapUntil;

    async Task OnTap(int i)
    {
        if (Environment.TickCount64 < SuppressTapUntil) return;
        Haptic.Tap();
        if (i == cur)
        {
            if (i == 2) { Pages.SearchPage.FocusQuery?.Invoke(); }
            else if (Shell.Current?.Navigation?.NavigationStack?.Count > 1) { try { await Shell.Current.GoToAsync("//" + Tabs[i].Route); } catch { } }
            return;
        }
        Dbg.Log("панель", "вкладка → " + Tabs[i].Route);
        cur = i;
        Refresh();
        try { await Shell.Current.GoToAsync("//" + Tabs[i].Route); } catch (Exception ex) { Dbg.Log("панель", "переход не удался: " + ex.Message); }
    }

    /// <summary>Нужна ли панель на этой странице (как и раньше решает Shell.TabBarIsVisible страницы).</summary>
    public static bool ShouldShow(Page p)
    {
        if (p == null) return true;
#if ANDROID
        // Флаг Shell.TabBarIsVisible=false стоит на самом Shell (прячет системную панель) и наследуется страницами,
        // поэтому читать его нельзя: прячем панель только на страницах из списка (где в XAML стоит False / Android=False).
        return p is not (Pages.BackupPage or Pages.ProcessingPage or Pages.TrackEditPage or Pages.ProcessSettingsPage or Pages.EqualizerPage
            or Pages.UpdatePage or Pages.QualityPage or Pages.ChartTrackPage or Pages.SavedPage or Pages.LyricsPage or Pages.DebugPage
            or Pages.PlaybackSettingsPage or Pages.StickersPage or Pages.KaratelSettingsPage or Pages.BanPage or Pages.AccountPage
            or Pages.PlayerPage or Pages.SettingsPage or Pages.BackEditPage);
#else
        try { return !p.IsSet(Shell.TabBarIsVisibleProperty) || Shell.GetTabBarIsVisible(p); }
        catch { return true; }
#endif
    }

    /// <summary>Пункты меню долгого нажатия (без значков; на iPhone значки задаёт IosTabs.MenuItems).</summary>
    public static List<(string Title, Action Run)> Items(int index)
    {
        static async void Go(string route) { try { await Shell.Current.GoToAsync(route); } catch { } }
        var l = new List<(string, Action)>();
        switch (index)
        {
            case 0:
                l.Add(("Рекомендации", () => Go("recs")));
                l.Add(("Мои скачанные", () => { Pages.TracksPage.Favorites = false; Go("tracks"); }));
                break;
            case 1:
                l.Add(("Яндекс Музыка", () => KaraokeApp.Pages.ChartsPage.Pick(Charts.Yandex)));
                l.Add(("Spotify", () => KaraokeApp.Pages.ChartsPage.Pick(Charts.Spotify)));
                l.Add(("Apple Music", () => KaraokeApp.Pages.ChartsPage.Pick(Charts.Apple)));
                break;
            case 2:
                var rec = HomeFeed.Recent.Take(3).ToList();
                if (rec.Count == 0) l.Add(("Нет недавних запросов", null));
                foreach (var q in rec) { var qq = q; l.Add((qq, () => Pages.SearchPage.RunQuery(qq))); }
                break;
            default:
                l.Add(("Настройки", () => Go("settings")));
                l.Add(("Debug settings", () => Go("debug")));
                break;
        }
        return l;
    }
}
