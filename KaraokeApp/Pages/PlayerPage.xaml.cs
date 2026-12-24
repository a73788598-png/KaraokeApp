using KaraokeApp.Audio;
using KaraokeApp.Models;
using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class PlayerPage : ContentPage
{
    static readonly Color Accent = Color.FromArgb("#FF3EA5");
    static readonly Color White = Color.FromArgb("#F4F4F8");
    static readonly Color Dim = Color.FromArgb("#8A8AA0");

    TrackItem track;
    static StemPlayer player => Playback.Player;
    IDispatcherTimer timer;
    List<LyricLine> lines = new();
    readonly List<Label> lineLabels = new();
    readonly List<(Span sung, Span rest)> lineSpans = new();
    readonly List<Span[]> lineGlow = new();   // три «хвостовых» символа с плавным цветом
    double lastFrac = -1;
    List<VocalTiming.LineWords> words;
    int lastChars = -1;
    int activeIndex = -1;
    bool dragging;
    bool settingMode;
    string mode = "karaoke";

    /// <summary>Обложка подстраивается: открыли микшер — чуть уменьшилась, закрыли — вернулась.</summary>
    double coverSide;

    /// <summary>Большая обложка занимает ровно столько места, сколько осталось между строкой трека и кнопками; меняет размер плавно.</summary>
    void FitCover()
    {
        // сторона = меньшее из ширины и высоты свободного места под обложку (ряд плеера), всегда квадрат
        double w = CoverHost.Width - 8, h = CoverHost.Height - 8;
        if (w <= 0 || h <= 0) return;
        double side = Math.Max(100, Math.Min(w - 32, h - 24));
        if (Math.Abs(side - coverSide) < 1.5) return;
        double from = coverSide > 0 ? coverSide : side;
        coverSide = side;
        BigCover.AbortAnimation("fit");
        if (Math.Abs(from - side) < 1.5) { BigCover.WidthRequest = side; BigCover.HeightRequest = side; return; }
        new Animation(v => { BigCover.WidthRequest = v; BigCover.HeightRequest = v; }, from, side, Easing.CubicOut)
            .Commit(BigCover, "fit", 16, 260);
    }

    public PlayerPage()
    {
        InitializeComponent();
#if ANDROID
        // Переключатель режимов на Android — прежний: тёмная плашка с тремя кнопками, без перетаскиваемой «таблетки»
        try
        {
            ModeThumb.IsVisible = false;
            ModeBar.GestureRecognizers.Clear();
            ModeBack.BackgroundColor = Application.Current.Resources.TryGetValue("BgColor", out var bgc) && bgc is Color bc ? bc : Color.FromArgb("#0A0A0F");
            ModeBack.StrokeThickness = 0;
            ModeBack.StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(12) };
            ModeBack.Margin = 0;
            foreach (var mb in new[] { ModeOriginal, ModeKaraoke, ModeVocal }) { mb.CornerRadius = 9; mb.HeightRequest = 38; }
        }
        catch { }
#endif
        MixerBox.IsVisible = Preferences.Get("mixer_open", true);
        SizeChanged += (_, _) => FitCover();
        CoverHost.SizeChanged += (_, _) => FitCover();
        ApplyView();
        Lyrics.GetPos = () => player?.Position ?? 0;
        Lyrics.IsPlaying = () => player?.IsPlaying ?? false;
        Lyrics.OnLongPress = (b, a) => _ = FixLinesAsync(b, a);
        Lyrics.OnSeek = t =>
        {
            Haptic.Tap();
            player?.Seek(t);
            if (player != null && !player.IsPlaying) Playback.Toggle();
        };
        LyricsScroll.SizeChanged += (_, _) =>
        {
            double half = Math.Max(0, LyricsScroll.Height / 2 - 24);
            LyricsStack.Padding = new Thickness(0, half, 0, half);
        };
    }

    bool opening, loadedEarly;
    static string cacheId, cacheLrc;
    static List<VocalTiming.LineWords> cacheWords;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (opening) return;

        var t = AppState.Current;
        if (t == null) { _ = Shell.Current.GoToAsync(".."); return; }
        bool same = Playback.Track?.Id == t.Id && Playback.Player != null;
        if (!same)
        {
            opening = true;
            TitleLabel.Text = t.Title;
            try { ExpBadge.IsVisible = t.IsExplicit; } catch { }
            ArtistLabel.Text = $"{t.Artist} · {t.ModeText}";
            CoverLetter.Text = t.Initial;
            Cover.BackgroundColor = t.CoverColor;
            CoverImage.Source = t.CoverFile;
            BigCoverImage.Source = t.CoverFile;
            BigCoverLetter.Text = t.Initial;
            BigCover.BackgroundColor = t.CoverColor;
            LoadTrack(t);   // текст и обложка появляются сразу, пока открывается звук
            loadedEarly = true;
            try
            {
                await Playback.OpenAsync(t);
            }
            catch (Exception ex)
            {
                opening = false;
                _ = DisplayAlert("Не удалось открыть трек", ex.Message, "OK");
                return;
            }
            opening = false;
        }
        if (loadedEarly)
        {
            loadedEarly = false;
            if (player != null)
            {
                PosSlider.Maximum = Math.Max(1, player.Duration);
                DurLabel.Text = "-" + CoverPalette.Time(player.Duration);
            }
        }
        else LoadTrack(t);

        RestoreMixer();
        Playback.Changed -= OnPlaybackChanged;
        Playback.Changed += OnPlaybackChanged;
        UpdatePlayIcon();
        UpdateOptions();

        if (timer == null)
        {
            timer = Dispatcher.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(100);
            timer.Tick += (_, _) => Tick();
        }
        timer.Start();
    }

    /// <summary>Показывает трек на экране: название, обложка, текст. Вызывается и при автопереходе на следующий.</summary>
    void LoadTrack(TrackItem t)
    {
        track = t;
        AppState.Current = t;
        TitleLabel.Text = t.Title;
        try { ExpBadge.IsVisible = t.IsExplicit; } catch { }
        ArtistLabel.Text = $"{t.Artist} · {t.ModeText}";
        CoverLetter.Text = t.Initial;
        Cover.BackgroundColor = t.CoverColor;
        CoverImage.Source = t.CoverFile;
        BigCoverImage.Source = t.CoverFile;
        BigCoverLetter.Text = t.Initial;
        BigCover.BackgroundColor = t.CoverColor;
        UpdateBackLabel();
        BuildLyrics();
        _ = PrepareTimingAsync();
        if (player != null)
        {
            PosSlider.Maximum = Math.Max(1, player.Duration);
            DurLabel.Text = "-" + CoverPalette.Time(player.Duration);
        }
        if (QueueOverlay.IsVisible) BuildQueue();
    }

    void OnPlaybackChanged() => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (Playback.Track == null) { _ = Shell.Current.GoToAsync(".."); return; }
        if (Playback.Track.Id != track?.Id) LoadTrack(Playback.Track);
        UpdatePlayIcon();
        UpdateOptions();
    });

    void UpdateOptions()
    {
        ShuffleButton.Source = "i_shuffle.png"; ShuffleButton.Opacity = Playback.Shuffle ? 1 : 0.45;
        RepeatButton.Source = "i_repeat.png"; RepeatButton.Opacity = Playback.Repeat > 0 ? 1 : 0.45;
        RepeatOne.IsVisible = Playback.Repeat == 2;
        Glow(ShuffleButton, Playback.Shuffle);
        Glow(RepeatButton, Playback.Repeat > 0);
        Glow(TextToggle, !showCover);
        Glow(DevicesButton, OutputRoute.PreferredId != 0);
        Glow(MixerToggle, MixerBox.IsVisible);
        if (QueueOverlay.IsVisible) BuildQueue();
        if (track != null) HeartButton.Source = track.Favorite ? "i_heart_red.png" : "i_heart_line.png";
    }

    /// <summary>Включённая кнопка подсвечивается мягкой розовой заливкой, выключенная — прозрачная.</summary>
    static void Glow(ImageButton b, bool on)
    {
        b.CornerRadius = (int)(b.HeightRequest / 2);
        b.BackgroundColor = on ? Accent.WithAlpha(0.24f) : Colors.Transparent;
    }

    // ---------- избранное и микшер ----------

    void OnHeart(object sender, EventArgs e)
    {
        if (track == null) return;
        Haptic.Tap();
        Hearts.Toggle(track);
        UpdateOptions();
    }

    void OnMixerToggle(object sender, EventArgs e)
    {
        Dispatcher.Dispatch(async () => { await Task.Delay(60); FitCover(); });
        Haptic.Tap();
        MixerBox.IsVisible = !MixerBox.IsVisible;
        Preferences.Set("mixer_open", MixerBox.IsVisible);
        UpdateOptions();
    }

    // ---------- обложка / текст ----------

    bool showCover = Preferences.Get("player_cover", false);

    void ApplyView()
    {
        LyricsHost.IsVisible = !showCover;
        BigCover.IsVisible = showCover;
        if (showCover)
        {
            // обложка должна быть квадратом: при каждом показе пересчитываем размер заново
            coverSide = 0;
            BigCover.HorizontalOptions = LayoutOptions.Center;
            Dispatcher.Dispatch(async () => { await Task.Delay(40); FitCover(); });
        }
        UpdateOptions();
    }

    async void OnToggleView(object sender, EventArgs e)
    {
        try
        {
            Haptic.Tap();
            showCover = !showCover;
            Preferences.Set("player_cover", showCover);
            var hide = showCover ? (VisualElement)LyricsHost : BigCover;
            var show = showCover ? (VisualElement)BigCover : LyricsHost;
            await hide.FadeTo(0, 120);
            ApplyView();
            show.Opacity = 0;
            await show.FadeTo(1, 180);
            hide.Opacity = 1;
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnToggleView: " + ex.Message); }
    }

    // нажатие на маленькую обложку сверху — открыть её на весь экран (или вернуть текст)
    void OnCoverTap(object sender, EventArgs e) => OnToggleView(sender, e);

    // ---------- устройства вывода ----------

    const double DevicesHeight = 520;

    async void OnDevices(object sender, EventArgs e)
    {
        try
        {
            Haptic.Press();
            await KaraokeApp.Controls.DeviceSheet.ShowAsync();
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnDevices: " + ex.Message); }
    }

    async void OnDevicesClose(object sender, EventArgs e)
    {
        try
        {
            if (!DevicesOverlay.IsVisible) return;
            Haptic.Tap();
            await Task.WhenAll(DevicesPanel.TranslateTo(0, DevicesHeight, 220, Easing.CubicIn), DevicesDim.FadeTo(0, 200));
            DevicesOverlay.IsVisible = false;
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnDevicesClose: " + ex.Message); }
    }

    void OnBluetoothSettings(object sender, EventArgs e) { Haptic.Tap(); OutputRoute.OpenBluetoothSettings(); }

    void BuildDevices()
    {
        DevicesStack.Children.Clear();
        int routed = Playback.Player?.RoutedId ?? 0;
        foreach (var d in OutputRoute.List(routed))
        {
            var dev = d;
            bool active = dev.Active;
            var row = new Border
            {
                BackgroundColor = active ? Accent.WithAlpha(0.16f) : Color.FromArgb("#1F1F2C"),
                Stroke = active ? Accent : Colors.Transparent, StrokeThickness = active ? 1.2 : 0,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(16) },
                Padding = new Thickness(16, 12),
                Content = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitionCollection(new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)),
                    Children =
                    {
                        new VerticalStackLayout
                        {
                            Spacing = 2,
                            Children =
                            {
                                new Label { Text = dev.Name, FontSize = 17, FontAttributes = FontAttributes.Bold, TextColor = active ? Accent : White, LineBreakMode = LineBreakMode.TailTruncation },
                                new Label { Text = dev.Phone ? $"Телефон · {dev.Kind}" : dev.Kind, FontSize = 13, TextColor = Dim }
                            }
                        }
                    }
                }
            };
            if (active)
            {
                var check = new Label { Text = "✓", FontSize = 22, FontAttributes = FontAttributes.Bold, TextColor = Accent, VerticalOptions = LayoutOptions.Center };
                ((Grid)row.Content).Add(check, 1);
            }
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) =>
            {
                Haptic.Press();
                OutputRoute.PreferredId = dev.Id;
                Playback.Player?.ReapplyOutput();
                await Task.Delay(350);
                BuildDevices();
                UpdateOptions();
            };
            row.GestureRecognizers.Add(tap);
            DevicesStack.Children.Add(row);
        }
    }

    void OnShuffle(object sender, EventArgs e) { Haptic.Tap(); Playback.ToggleShuffle(); }
    void OnRepeat(object sender, EventArgs e) { Haptic.Tap(); Playback.CycleRepeat(); }
    void OnNext(object sender, EventArgs e) { Haptic.Tap(); Playback.Next(auto: false); }
    void OnPrev(object sender, EventArgs e) { Haptic.Tap(); Playback.Previous(); }

    double queueH = 620;
    const double RowH = 72;

    async void OnQueue(object sender, EventArgs e)
    {
        try
        {
            Haptic.Press();
            queueH = Math.Max(480, Height * 0.86) + 70;
            QueuePanel.HeightRequest = queueH;
            BuildQueue();
            QueuePanel.TranslationY = queueH;
            QueueDim.Opacity = 0;
            QueueOverlay.IsVisible = true;
            await Task.WhenAll(
                QueuePanel.TranslateTo(0, 0, 280, Easing.CubicOut),
                QueueDim.FadeTo(1, 220));
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnQueue: " + ex.Message); }
    }

    /// <summary>Потянули шторку очереди вниз — закрывается.</summary>
    async void OnQueuePan(object sender, PanUpdatedEventArgs e)
    {
        try
        {
            switch (e.StatusType)
            {
                case GestureStatus.Running:
                    QueuePanel.TranslationY = Math.Max(0, e.TotalY);
                    QueueDim.Opacity = Math.Clamp(1 - e.TotalY / queueH, 0, 1);
                    break;
                case GestureStatus.Completed:
                case GestureStatus.Canceled:
                    if (QueuePanel.TranslationY > 110) OnQueueClose(sender, EventArgs.Empty);
                    else await Task.WhenAll(QueuePanel.TranslateTo(0, 0, 160, Easing.CubicOut), QueueDim.FadeTo(1, 160));
                    break;
            }
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnQueuePan: " + ex.Message); }
    }

    /// <summary>Потянули плеер за обложку/название вниз — закрывается.</summary>
    async void OnPagePan(object sender, PanUpdatedEventArgs e)
    {
        try
        {
            if (Content == null) return;
            switch (e.StatusType)
            {
                case GestureStatus.Running:
                    Content.TranslationY = Math.Max(0, e.TotalY);
                    break;
                case GestureStatus.Completed:
                case GestureStatus.Canceled:
                    if (Content.TranslationY > 120)
                    {
                        Haptic.Tap();
                        await Shell.Current.GoToAsync("..");
                        Content.TranslationY = 0;
                    }
                    else await Content.TranslateTo(0, 0, 160, Easing.CubicOut);
                    break;
            }
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnPagePan: " + ex.Message); }
    }

    async void OnQueueClose(object sender, EventArgs e)
    {
        try
        {
            if (!QueueOverlay.IsVisible) return;
            Haptic.Tap();
            await Task.WhenAll(
                QueuePanel.TranslateTo(0, queueH, 220, Easing.CubicIn),
                QueueDim.FadeTo(0, 200));
            QueueOverlay.IsVisible = false;
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnQueueClose: " + ex.Message); }
    }

    void OnQueueShuffle(object sender, TappedEventArgs e) { Haptic.Tap(); Playback.ToggleShuffle(); BuildQueue(); }
    void OnQueueRepeat(object sender, TappedEventArgs e) { Haptic.Tap(); Playback.CycleRepeat(); BuildQueue(); }

    void BuildQueue()
    {
        QueueStack.Children.Clear();
        var order = Playback.Order();
        int cur = order.FindIndex(t => t.Id == Playback.Track?.Id);
        QueueCount.Text = $"Треков: {order.Count}" + (Playback.Shuffle ? " · вперемешку" : "");
        QShuffle.BackgroundColor = Playback.Shuffle ? Accent.WithAlpha(0.28f) : Color.FromArgb("#2A2A38");
        QRepeat.BackgroundColor = Playback.Repeat > 0 ? Accent.WithAlpha(0.28f) : Color.FromArgb("#2A2A38");
        QRepeatLabel.Text = Playback.Repeat == 2 ? "Повтор трека" : "Повторять";

        if (cur >= 0) QueueStack.Children.Add(Row(order[cur], cur, true));
        for (int i = cur + 1; i < order.Count; i++) QueueStack.Children.Add(Row(order[i], i, false));
        if (cur + 1 >= order.Count)
            QueueStack.Children.Add(new Label
            {
                Text = Playback.Repeat == 1 ? "Дальше плейлист начнётся сначала" : "Дальше треков нет",
                FontSize = 14, TextColor = Dim, Margin = new Thickness(2, 12)
            });

        View Row(TrackItem t, int index, bool current)
        {
            var cover = new Border
            {
                WidthRequest = 56, HeightRequest = 56, StrokeThickness = 0, BackgroundColor = t.CoverColor,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(8) },
                Content = new Grid
                {
                    Children =
                    {
                        new Label { Text = t.Initial, FontSize = 22, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#0A0A0F"),
                                    HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center },
                        new Image { Source = t.CoverFile, Aspect = Aspect.AspectFill }
                    }
                }
            };
            var texts = new VerticalStackLayout
            {
                Spacing = 3, VerticalOptions = LayoutOptions.Center,
                Children =
                {
                    new Label { Text = t.Title, FontSize = 17, LineBreakMode = LineBreakMode.TailTruncation, TextColor = current ? Accent : White },
                    new Label { Text = t.Artist, FontSize = 14, TextColor = Dim, LineBreakMode = LineBreakMode.TailTruncation }
                }
            };
            var grid = new Grid
            {
                HeightRequest = RowH, ColumnSpacing = 14, BackgroundColor = Color.FromArgb("#1A1A24"),
                ColumnDefinitions = { new ColumnDefinition(56), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }
            };
            grid.Add(cover, 0); grid.Add(texts, 1);

            if (current)
            {
                var play = new Border
                {
                    WidthRequest = 46, HeightRequest = 46, BackgroundColor = White, StrokeThickness = 0, VerticalOptions = LayoutOptions.Center,
                    StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(23) },
                    Content = new Label { Text = Playback.IsPlaying ? "❚❚" : "▶", FontSize = 16, TextColor = Color.FromArgb("#0A0A0F"),
                                          HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center }
                };
                var pt = new TapGestureRecognizer();
                pt.Tapped += (_, _) => { Haptic.Tap(); Playback.Toggle(); BuildQueue(); };
                play.GestureRecognizers.Add(pt);
                grid.Add(play, 2);
                return grid;
            }

            // ручка «≡»: потянуть — переставить, нажать — меню
            var handle = new Label
            {
                Text = "≡", FontSize = 34, TextColor = White, WidthRequest = 56, HeightRequest = RowH,
                HorizontalTextAlignment = TextAlignment.Center, VerticalTextAlignment = TextAlignment.Center
            };
            int from = index;
            double lastY = 0;
            var pan = new PanGestureRecognizer();
            pan.PanUpdated += async (_, e) =>
            {
                switch (e.StatusType)
                {
                    case GestureStatus.Started:
                        lastY = 0;
                        grid.ZIndex = 10; grid.BackgroundColor = Color.FromArgb("#2A2A38"); Haptic.Press();
                        break;
                    case GestureStatus.Running:
                        lastY = e.TotalY;
                        grid.TranslationY = e.TotalY;
                        break;
                    case GestureStatus.Canceled:
                    case GestureStatus.Completed:
                        // при отмене (прокрутка списка «перехватила» палец) TotalY приходит нулевым — берём последнее значение
                        int to = Math.Clamp(from + (int)Math.Round(lastY / RowH), cur + 1, order.Count - 1);
                        grid.ZIndex = 0;
                        if (to != from) { Playback.MoveInQueue(from, to); BuildQueue(); }
                        else { grid.BackgroundColor = Color.FromArgb("#1A1A24"); await grid.TranslateTo(0, 0, 120); }
                        break;
                }
            };
            handle.GestureRecognizers.Add(pan);
            var htap = new TapGestureRecognizer();
            htap.Tapped += async (_, _) =>
            {
                Haptic.Tap();
                string pick = await DisplayActionSheet(t.Title, "Отмена", null, "Играть следующим", "В конец очереди");
                if (pick == "Играть следующим") { Playback.MoveInQueue(from, cur + 1); BuildQueue(); }
                else if (pick == "В конец очереди") { Playback.MoveInQueue(from, order.Count - 1); BuildQueue(); }
            };
            handle.GestureRecognizers.Add(htap);
            grid.Add(handle, 2);

            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) =>
            {
                Haptic.Press();
                OnQueueClose(null, EventArgs.Empty);
                try { Playback.Open(t); }
                catch (Exception ex) { _ = DisplayAlert("Не удалось открыть трек", ex.Message, "OK"); }
            };
            texts.GestureRecognizers.Add(tap);
            cover.GestureRecognizers.Add(tap);
            return grid;
        }
    }

    static bool IsPause(string s) => s.Trim() == "• • •";
    int countShown;

    /// <summary>3, 2, 1 перед началом пения — после вступления или длинной паузы.</summary>
    void UpdateCountdown(double pos, int idx)
    {
        int shown = 0;
        if (lines.Count > 0 && (idx < 0 || IsPause(lines[idx].Text)))
        {
            int n = idx + 1;
            while (n < lines.Count && IsPause(lines[n].Text)) n++;
            if (n < lines.Count)
            {
                double rem = lines[n].Time - pos;
                if (rem > 0 && rem <= 3) shown = (int)Math.Ceiling(rem);
            }
        }
        if (shown == 0 && lines.Count > 0 && idx >= 0 && !IsPause(lines[idx].Text))
        {
            double ge = Lyrics.GapEndAt(pos);
            if (ge > 0) { double rem = ge - pos; if (rem > 0 && rem <= 3) shown = (int)Math.Ceiling(rem); }
        }
        if (shown != countShown)
        {
            countShown = shown;
            CountLabel.IsVisible = shown > 0;
            CountLabel.Text = shown.ToString();
        }
    }

    /// <summary>Музыка не останавливается: при выходе она продолжает играть в мини-плеере.</summary>
    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        timer?.Stop();
        Playback.Changed -= OnPlaybackChanged;
    }

    void RestoreMixer()
    {
        // сначала запоминаем, потом ставим — иначе первый ползунок перезаписывал остальные нулями
        double lead = Playback.Volumes[0], back = Playback.Volumes[1], music = Playback.Volumes[2];
        settingMode = true;
        LeadSlider.Value = lead;
        BackSlider.Value = back;
        MusicSlider.Value = music;
        settingMode = false;
        mode = Playback.Mode;
        ApplyVolumes();
        StyleModes();
    }

    bool HasTextBacking;

    void UpdateBackLabel()
    {
        bool hasBack = track?.Mode == "neural" || HasTextBacking;
        BackSlider.IsEnabled = true;   // ползунок всегда обычный, даже если подпевок нет
        BackLabel.Text = "●  Подпевки";
        BackLabel.Opacity = BackSlider.Opacity = BackValue.Opacity = 1;
    }

    void OnBackOff(object sender, TappedEventArgs e)
    {
        Haptic.Tap();
        BackSlider.Value = 0;
        BackNote.IsVisible = false;
    }

    void BuildLyrics()
    {
        LyricsStack.Children.Clear();
        lineLabels.Clear();
        words = null;
        activeIndex = -1;
        lastChars = -1;
        lines = LyricLine.ParseLrc(track.SyncedLyrics);
        countShown = 0;
        CountLabel.IsVisible = false;

        LyricsScroll.IsVisible = true;
        Lyrics.IsVisible = false;
        if (lines.Count == 0)
        {
            var text = string.IsNullOrWhiteSpace(track.PlainLyrics)
                ? "Текст для этого трека не найден"
                : track.PlainLyrics;
            foreach (var l in text.Replace("\r", "").Split('\n'))
            {
                LyricsStack.Children.Add(new Label { Text = l, FontSize = 18, TextColor = Dim, Margin = new Thickness(0, 4) });
            }
            var add = new Button
            {
                Text = string.IsNullOrWhiteSpace(track.PlainLyrics) ? "Добавить текст" : "Синхронизировать текст",
                HorizontalOptions = LayoutOptions.Start,
                Padding = new Thickness(20, 0),
                Margin = new Thickness(0, 16, 0, 0)
            };
            add.Clicked += OnEditLyrics;
            LyricsStack.Children.Add(add);
            return;
        }

        // синхронный текст рисует холст: плавная прокрутка и заливка на каждом кадре
        LyricsScroll.IsVisible = false;
        Lyrics.IsVisible = true;
        Lyrics.SetLines(lines);
    }

    int lastLeft = -1;

    void Tick()
    {
        if (player == null) return;
        double pos = player.Position;
        if (!dragging)
        {
            PosSlider.Value = pos;
            TimeLabel.Text = CoverPalette.Time(pos);
            int left = (int)Math.Max(0, Math.Ceiling(player.Duration - pos));
            if (left != lastLeft) { lastLeft = left; DurLabel.Text = "-" + CoverPalette.Time(left); }
        }

        if (lines.Count == 0) return;
        int idx = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Time <= pos + 0.1) idx = i; else break;
        }
        activeIndex = idx;

        UpdateCountdown(pos, idx);
        // «• • •» в начале — это точки вступления, а не текст: пока идут только они, подсказка остаётся
        int realIdx = idx;
        while (realIdx >= 0 && IsPause(lines[realIdx].Text)) realIdx--;
        bool showNote = realIdx < 0 && pos < 6.0;   // в начале трека, пока не пошёл настоящий текст, но не дольше ~6 с
        if (BackNote.IsVisible != showNote) BackNote.IsVisible = showNote;
    }

    /// <summary>Анализ голоса: самоподстройка строк (один раз на трек) и пословная разметка.</summary>
    async Task PrepareTimingAsync()
    {
        var t = track;
        if (t == null || !t.HasLyrics) return;
        try
        {
            // текст, выровненный старой версией подстройки, мог уехать на строку — берём исходный
            string source = t.OriginalLyrics;
            if (source == null && t.Refined && !t.ManualSync && t.LyricsSource != "user")
            {
                try
                {
                    var found = await LrcLib.SearchAsync($"{t.Artist} {t.Title}".Trim());
                    var cand = found.FirstOrDefault(r => r.HasSynced && Math.Abs(r.Duration - t.Duration) < 6)?.SyncedLyrics;
                    if (cand != null && LyricsMatch.SameText(LyricLine.ParseLrc(t.SyncedLyrics), LyricLine.ParseLrc(cand)))
                        source = cand;
                }
                catch { }
            }
            source ??= t.SyncedLyrics;
            bool needRefine = !t.ManualSync && t.RefineVersion < VocalTiming.RefineVersion;

            await Task.Delay(40);   // сначала экран рисуется, потом тяжёлый анализ
            if (t != track) return;
            if (!needRefine && cacheId == t.Id && cacheLrc == t.SyncedLyrics && cacheWords != null)
            {
                words = cacheWords;
                Lyrics.SetWords(cacheWords);
                await ApplyBackAsync(t, LyricLine.ParseLrc(t.SyncedLyrics), cacheWords);
                return;
            }

            var (refined, w) = await Task.Run(() =>
            {
                var voice = VocalTiming.Load(t.Id);
                var current = LyricLine.ParseLrc(needRefine ? source : t.SyncedLyrics);
                if (needRefine) current = VocalTiming.Refine(current, voice);
                return (needRefine ? current : null, VocalTiming.Words(current, voice));
            });
            if (t != track) return;
            if (refined != null)
            {
                t.OriginalLyrics ??= source;
                t.SyncedLyrics = Lrc.Build(refined);
                t.Refined = true;
                t.RefineVersion = VocalTiming.RefineVersion;
                Library.Save();
                BuildLyrics();
            }
            words = w;
            cacheId = t.Id; cacheLrc = t.SyncedLyrics; cacheWords = w;
            Lyrics.SetWords(w);
            // подпевки: всё, что в скобках, звучит как бэк-вокал
            await ApplyBackAsync(t, LyricLine.ParseLrc(t.SyncedLyrics), w);
        }
        catch
        {
            // без анализа просто подсвечиваем строки целиком
        }
    }

    /// <summary>
    /// Долгое нажатие на строку, которая поётся прямо сейчас: весь текст после неё встаёт на место
    /// (исправляет «убегает/отстаёт на строчку»). Запоминается для этого трека.
    /// </summary>
    async Task FixLinesAsync(int b, int a)
    {
        var t = track;
        if (t == null || b < 0) return;
        if (b == a) { await ToggleBackAsync(b); return; }
        if (a < 0) return;
        var ls = LyricLine.ParseLrc(t.SyncedLyrics);
        int n = ls.Count;
        if (b >= n || a >= n || Math.Abs(a - b) > 8) return;
        Haptic.Press();
        var old = ls.Select(l => l.Time).ToArray();
        var nt = (double[])old.Clone();
        if (a > b)
        {
            // текст спешит: строка b должна стать активной сейчас, остальные — позже
            for (int j = b; j < n; j++) { int k = j + (a - b); nt[j] = k < n ? old[k] : old[n - 1] + (k - n + 1) * 3.0; }
        }
        else
        {
            // текст отстаёт: строки между a и b сжимаем, дальше сдвигаем раньше
            for (int j = a + 1; j < b; j++) nt[j] = old[a] + 0.05 * (j - a);
            for (int j = b; j < n; j++) nt[j] = old[j - (b - a)];
        }
        for (int j = 1; j < n; j++) if (nt[j] < nt[j - 1] + 0.05) nt[j] = nt[j - 1] + 0.05;
        for (int j = 0; j < n; j++) ls[j] = new LyricLine { Time = nt[j], Text = ls[j].Text };
        t.SyncedLyrics = Lrc.Build(ls);
        t.Refined = true;
        t.RefineVersion = VocalTiming.RefineVersion;
        _ = Task.Run(Library.Save);
        Lyrics.SetLines(ls);
        lines = ls;
        try
        {
            var w = await Task.Run(() => VocalTiming.Words(ls, VocalTiming.Load(t.Id)));
            if (t != track) return;
            words = w;
            Lyrics.SetWords(w);
            await ApplyBackAsync(t, ls, w);
        }
        catch { }
    }

    bool[] backState;

    /// <summary>Подпевки: скобки в тексте + строки, где бэк-дорожка громче основной + ручные отметки.</summary>
    async Task ApplyBackAsync(TrackItem t, List<LyricLine> ls, List<VocalTiming.LineWords> w)
    {
        var marks = VocalTiming.ParseMarks(t.BackMarks);
        var (segs, state) = await Task.Run(() =>
        {
            // Подпевки: строки, которые назвал Gemini (если подключён ключ), плюс ручные отметки — они главнее.
            // Автоматика по скобкам и по сравнению дорожек отключена: она путала строки.
            bool[] auto = null;
            if (t.AiBackDone && t.AiBackLines == ls.Count)
            {
                var ai = GeminiBack.Parse(t.AiBack);
                auto = new bool[ls.Count];
                foreach (var i in ai) if (i >= 0 && i < auto.Length) auto[i] = true;
            }
            var sg = VocalTiming.AllBackSegments(ls, w, marks, auto, out var st, false);
            // список подпевок, изменённый вручную («Изменить подпевки»), заменяет автоматику целиком
            if (t.BackTimes != null)
            {
                var m = VocalTiming.ParseTimes(t.BackTimes);
                sg = VocalTiming.MergeSegs(m);
                st = new bool[ls.Count];
                for (int i = 0; i < ls.Count; i++)
                {
                    var (a0, b0) = VocalTiming.LineSpan(ls, i);
                    st[i] = VocalTiming.LineIsBack(m, a0, b0);
                }
            }
            return (sg, st);
        });
        if (t != track) return;
        backState = state;
        Lyrics.SetBackLines(state);
        Playback.SetBackSegments(t.Id, segs);
        try
        {
            double sum = segs.Sum(x => x.e - x.s);
            lastSegInfo = $"Отрезков подпевок: {segs.Count}, всего {sum:0} с из {Playback.Player?.Duration ?? 0:0} с.\n" +
                string.Join("\n", segs.Take(8).Select(x => $"{VocalTiming.FormatTime(x.s)} — {VocalTiming.FormatTime(x.e)}")) +
                (segs.Count > 8 ? "\n…" : "") + (t.BackTimes != null ? "\n(ручной список из редактора)" : "");
        }
        catch { }
        // подпевок нет: бэк-дорожка идёт по ползунку основного голоса (в ней часть основного голоса)
        bool none = segs.Count == 0 && (t.BackTimes != null || (t.AiBackDone && t.AiBackLines == ls.Count));
        Playback.SetBackMuted(t.Id, none);
    }

    CancellationTokenSource backCheckCts;

    /// <summary>«Проверить подпевки»: Gemini заново слушает трек. Если подпевок нет, бэк-дорожка отключается.</summary>
    async void OnBackCheck(object sender, TappedEventArgs e)
    {
        try
        {
            var t = track;
            if (t == null || t.Mode != "neural") { await DisplayAlert("Подпевки", "Проверка работает для треков, разделённых нейросетью.", "OK"); return; }
            if (!GeminiBack.Enabled) { await DisplayAlert("Нужен Gemini", "Нет связи с сервером Gemini. Можно вставить свой ключ в «Настройках».", "OK"); return; }
            if (string.IsNullOrWhiteSpace(t.SyncedLyrics)) { await DisplayAlert("Подпевки", "Сначала нужен текст трека.", "OK"); return; }
            Haptic.Tap();
            BackCheckLabel.Text = "Gemini слушает трек…";
            BackCheckLabel.IsEnabled = false;
            backCheckCts?.Cancel();
            backCheckCts = new CancellationTokenSource();
            try
            {
                await GeminiBack.AnalyzeAsync(t, backCheckCts.Token);
                if (t != track) return;
                if (words != null) await ApplyBackAsync(t, LyricLine.ParseLrc(t.SyncedLyrics), words);
                int n = GeminiBack.Parse(t.AiBack).Count;
                await DisplayAlert("Проверка подпевок", n == 0
                    ? "Подпевок в этом треке не найдено. Остатки голоса в режиме караоке теперь не слышны. Если подпевки всё-таки есть, отметьте их через карандашик → «Изменить подпевки»."
                    : $"Найдено строк с подпевками: {n}. Если что-то не так, исправьте через карандашик → «Изменить подпевки».", "OK");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { await DisplayAlert("Не получилось", ex.Message, "OK"); }
            finally { BackCheckLabel.Text = "Проверить подпевки (Gemini)"; BackCheckLabel.IsEnabled = true; }
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnBackCheck: " + ex.Message); }
    }

    /// <summary>Долгое нажатие на строку, которая и так подсвечена, — отметить/снять отметку «подпевка».</summary>
    async Task ToggleBackAsync(int i)
    {
        var t = track;
        if (t == null || words == null || i >= words.Count) return;
        var marks = VocalTiming.ParseMarks(t.BackMarks);
        bool now = backState != null && i < backState.Length && backState[i];
        marks[i] = !now;
        t.BackMarks = VocalTiming.FormatMarks(marks);
        _ = Task.Run(Library.Save);
        Haptic.Press();
        await ApplyBackAsync(t, LyricLine.ParseLrc(t.SyncedLyrics), words);
        if (lastSegInfo != null) KaraokeApp.Services.Dbg.Log("подпевки", lastSegInfo.Replace('\n', ' ')); // только в Debug settings
    }

    string lastSegInfo;

    void UpdatePlayIcon()
    {
        PlayButton.Source = player != null && player.IsPlaying ? "pause_icon.png" : "play_icon.png";
    }

    void OnPlayPause(object sender, EventArgs e) { Haptic.Press(); Playback.Toggle(); }

    void OnBack10(object sender, EventArgs e) { Haptic.Tap(); player?.Seek(player.Position - 10); }
    void OnFwd10(object sender, EventArgs e) { Haptic.Tap(); player?.Seek(player.Position + 10); }

    void OnDragStarted(object sender, EventArgs e) => dragging = true;

    void OnDragCompleted(object sender, EventArgs e)
    {
        dragging = false;
        player?.Seek(PosSlider.Value);
    }

    void OnModeOriginal(object sender, EventArgs e) => SetMode("original");
    void OnModeKaraoke(object sender, EventArgs e) => SetMode("karaoke");
    void OnModeVocal(object sender, EventArgs e) => SetMode("vocal");

    void SetMode(string m)
    {
        Haptic.Tap();
        mode = m;
        Playback.Mode = m;
        settingMode = true;
        switch (m)
        {
            case "original": LeadSlider.Value = 100; BackSlider.Value = 100; MusicSlider.Value = 100; break;
            case "karaoke": LeadSlider.Value = 0; BackSlider.Value = 40; MusicSlider.Value = 100; break;
            case "vocal": LeadSlider.Value = 100; BackSlider.Value = 100; MusicSlider.Value = 0; break;
        }
        settingMode = false;
        ApplyVolumes();
        StyleModes();
    }

    void OnVolumeChanged(object sender, ValueChangedEventArgs e)
    {
        if (settingMode) return; // значения ставит код — применим один раз в конце
        mode = "custom";
        Playback.Mode = mode;
        StyleModes();
        ApplyVolumes();
    }

    void ApplyVolumes()
    {
        LeadValue.Text = $"{(int)LeadSlider.Value}%";
        BackValue.Text = $"{(int)BackSlider.Value}%";
        MusicValue.Text = $"{(int)MusicSlider.Value}%";
        Playback.SetVolumes(LeadSlider.Value, BackSlider.Value, MusicSlider.Value);
    }

    // ---- перетаскиваемый переключатель режима ----
    static readonly string[] ModeNames = { "original", "karaoke", "vocal" };
    double modeSeg, modeStartX;

    void OnModeBarSized(object s, EventArgs e)
    {
        double w = ModeBar.Width - 6;
        if (w <= 0) return;
        modeSeg = w / 3;
        ModeThumb.WidthRequest = modeSeg;
        MoveThumb(false);
    }

    void MoveThumb(bool animate)
    {
        int i = Array.IndexOf(ModeNames, mode);
        ModeThumb.BackgroundColor = Color.FromArgb("#80FF3EA5");
        if (i < 0) { ModeThumb.Opacity = 0; return; }
        if (modeSeg <= 0) return;
        ModeThumb.Opacity = 1;
        if (animate) _ = ModeThumb.TranslateTo(i * modeSeg, 0, 220, Easing.CubicOut);
        else ModeThumb.TranslationX = i * modeSeg;
    }

    void OnModePan(object s, PanUpdatedEventArgs e)
    {
        if (modeSeg <= 0) return;
        switch (e.StatusType)
        {
            case GestureStatus.Started:
                modeStartX = ModeThumb.TranslationX;
                ModeThumb.Opacity = 1;
                Haptic.Tap();
                break;
            case GestureStatus.Running:
                ModeThumb.TranslationX = Math.Clamp(modeStartX + e.TotalX, 0, 2 * modeSeg);
                break;
            case GestureStatus.Completed:
            case GestureStatus.Canceled:
                int idx = (int)Math.Round(Math.Clamp(ModeThumb.TranslationX / modeSeg, 0, 2));
                if (ModeNames[idx] != mode) SetMode(ModeNames[idx]);
                else MoveThumb(true);
                break;
        }
    }

    bool nativeModeInit;
    void StyleModes()
    {
        if (KaraokeApp.Controls.NativeModeBar.Supported)
        {
            if (!nativeModeInit)
            {
                nativeModeInit = true;
                ModeBar.IsVisible = false; NativeMode.IsVisible = true;
                NativeMode.Selected += i => { if (i >= 0 && i < ModeNames.Length && ModeNames[i] != mode) SetMode(ModeNames[i]); };
            }
            NativeMode.SelectedIndex = Array.IndexOf(ModeNames, mode);
        }
        MoveThumb(true);
        Paint(ModeOriginal, mode == "original");
        Paint(ModeKaraoke, mode == "karaoke");
        Paint(ModeVocal, mode == "vocal");
        ModeTitle.Text = mode switch
        {
            "original" => "ОРИГИНАЛ",
            "karaoke" => "КАРАОКЕ",
            "vocal" => "ТОЛЬКО ГОЛОС",
            _ => "СВОЙ МИКС"
        };

        static void Paint(Button b, bool on)
        {
#if ANDROID
            // Android: как было раньше — выбранный режим закрашен акцентом, без «таблетки»
            b.BackgroundColor = on ? (Application.Current.Resources.TryGetValue("AccentColor", out var ac) && ac is Color c ? c : Color.FromArgb("#FF3EA5")) : Colors.Transparent;
            b.TextColor = on ? Color.FromArgb("#0A0A0F") : Color.FromArgb("#C8C8D6");
#else
            b.BackgroundColor = Colors.Transparent;   // фон рисует «таблетка» под кнопками
            b.TextColor = on ? Color.FromArgb("#FFFFFF") : Color.FromArgb("#C8C8D6");
#endif
        }
    }

    async void OnBack(object sender, EventArgs e) { try { await Shell.Current.GoToAsync(".."); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }

    async void OnEditTrack(object sender, EventArgs e)
    {
        try
        {
            if (track == null) return;
            AppState.Current = track;
            await Shell.Current.GoToAsync("edit");
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnEditTrack: " + ex.Message); }
    }

    async void OnEditLyrics(object sender, EventArgs e)
    {
        try
        {
            if (track == null) return;
            AppState.Current = track;
            await Shell.Current.GoToAsync("lyrics");
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnEditLyrics: " + ex.Message); }
    }

    async void OnDelete(object sender, EventArgs e)
    {
        try
        {
            if (track == null) return;
            if (!await DisplayAlert("Удалить трек?", $"«{track.Title}» и его дорожки будут удалены с телефона.", "Удалить", "Отмена"))
                return;
            timer?.Stop();
            Playback.Changed -= OnPlaybackChanged;
            if (Playback.Track?.Id == track.Id) Playback.Stop();
            Library.Remove(track);
            await Shell.Current.GoToAsync("..");
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnDelete: " + ex.Message); }
    }
}
