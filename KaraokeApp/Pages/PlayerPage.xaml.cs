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
    List<VocalTiming.LineWords> words;
    int lastChars = -1;
    int activeIndex = -1;
    bool dragging;
    bool settingMode;
    string mode = "karaoke";

    public PlayerPage()
    {
        InitializeComponent();
        LyricsScroll.SizeChanged += (_, _) =>
        {
            double half = Math.Max(0, LyricsScroll.Height / 2 - 24);
            LyricsStack.Padding = new Thickness(0, half, 0, half);
        };
    }

    bool opening;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (opening) return;

        var t = AppState.Current;
        if (t == null) { _ = Shell.Current.GoToAsync(".."); return; }
        bool same = Playback.Track?.Id == t.Id && Playback.Player != null;
        if (!same)
        {
            try
            {
                Playback.Open(t);
            }
            catch (Exception ex)
            {
                _ = DisplayAlert("Не удалось открыть трек", ex.Message, "OK");
                return;
            }
        }
        LoadTrack(t);

        RestoreMixer();
        Playback.Changed -= OnPlaybackChanged;
        Playback.Changed += OnPlaybackChanged;
        UpdatePlayIcon();
        UpdateOptions();

        if (timer == null)
        {
            timer = Dispatcher.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(50);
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
        ArtistLabel.Text = $"{t.Artist} · {t.ModeText}";
        CoverLetter.Text = t.Initial;
        Cover.BackgroundColor = t.CoverColor;
        CoverImage.Source = t.CoverFile;
        UpdateBackLabel();
        BuildLyrics();
        _ = PrepareTimingAsync();
        if (player != null)
        {
            PosSlider.Maximum = Math.Max(1, player.Duration);
            DurLabel.Text = CoverPalette.Time(player.Duration);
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
        ShuffleButton.Source = Playback.Shuffle ? "shuffle_on.png" : "shuffle_off.png";
        RepeatButton.Source = Playback.Repeat > 0 ? "repeat_on.png" : "repeat_off.png";
        RepeatOne.IsVisible = Playback.Repeat == 2;
    }

    void OnShuffle(object sender, EventArgs e) => Playback.ToggleShuffle();
    void OnRepeat(object sender, EventArgs e) => Playback.CycleRepeat();
    void OnNext(object sender, EventArgs e) => Playback.Next(auto: false);
    void OnPrev(object sender, EventArgs e) => Playback.Previous();

    void OnQueue(object sender, EventArgs e)
    {
        BuildQueue();
        QueueOverlay.IsVisible = true;
    }

    void OnQueueClose(object sender, EventArgs e) => QueueOverlay.IsVisible = false;

    void BuildQueue()
    {
        QueueStack.Children.Clear();
        var order = Playback.Order();
        int cur = order.FindIndex(t => t.Id == Playback.Track?.Id);
        QueueStack.Children.Add(Caption("Сейчас играет"));
        if (cur >= 0) QueueStack.Children.Add(Row(order[cur], true));
        QueueStack.Children.Add(Caption("Далее"));
        int shown = 0;
        for (int i = cur + 1; i < order.Count; i++, shown++) QueueStack.Children.Add(Row(order[i], false));
        if (shown == 0)
            QueueStack.Children.Add(new Label
            {
                Text = Playback.Repeat == 1 ? "Дальше плейлист начнётся сначала" : "Дальше треков нет",
                FontSize = 14, TextColor = Dim, Margin = new Thickness(0, 4)
            });

        static Label Caption(string text) => new()
        {
            Text = text.ToUpperInvariant(), FontSize = 12, FontAttributes = FontAttributes.Bold,
            TextColor = Dim, Margin = new Thickness(0, 10, 0, 2)
        };

        View Row(TrackItem t, bool current)
        {
            var g = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star) }, Padding = new Thickness(0, 6) };
            g.Add(new VerticalStackLayout
            {
                Spacing = 2,
                Children =
                {
                    new Label { Text = t.Title, FontSize = 16, FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.TailTruncation, TextColor = current ? Accent : White },
                    new Label { Text = t.Artist, FontSize = 13, TextColor = Dim, LineBreakMode = LineBreakMode.TailTruncation }
                }
            });
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) =>
            {
                QueueOverlay.IsVisible = false;
                try { Playback.Open(t); }
                catch (Exception ex) { _ = DisplayAlert("Не удалось открыть трек", ex.Message, "OK"); }
            };
            g.GestureRecognizers.Add(tap);
            return g;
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
        BackSlider.IsEnabled = hasBack;
        BackLabel.Text = hasBack ? "Подпевки" : "Подпевки —";
        BackLabel.Opacity = BackSlider.Opacity = BackValue.Opacity = hasBack ? 1 : 0.4;
    }

    void BuildLyrics()
    {
        LyricsStack.Children.Clear();
        lineLabels.Clear();
        lineSpans.Clear();
        words = null;
        activeIndex = -1;
        lastChars = -1;
        lines = LyricLine.ParseLrc(track.SyncedLyrics);
        countShown = 0;
        CountLabel.IsVisible = false;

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

        foreach (var line in lines)
        {
            var sung = new Span { Text = "", TextColor = Accent, FontSize = 20, FontAttributes = FontAttributes.Bold };
            var rest = new Span { Text = line.Text, TextColor = Dim, FontSize = 20, FontAttributes = FontAttributes.Bold };
            var label = new Label
            {
                FormattedText = new FormattedString { Spans = { sung, rest } },
                LineBreakMode = LineBreakMode.WordWrap,
                Padding = new Thickness(0, 8),
                AnchorX = 0,
                AnchorY = 0.5
            };
            lineSpans.Add((sung, rest));
            var t = line.Time;
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) =>
            {
                player?.Seek(t + 0.01);
                if (player != null && !player.IsPlaying) Playback.Toggle();
            };
            label.GestureRecognizers.Add(tap);
            LyricsStack.Children.Add(label);
            lineLabels.Add(label);
        }
    }

    void Tick()
    {
        if (player == null) return;
        double pos = player.Position;
        if (!dragging)
        {
            PosSlider.Value = pos;
            TimeLabel.Text = CoverPalette.Time(pos);
        }

        if (lines.Count == 0 || lineSpans.Count != lines.Count) return;
        int idx = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].Time <= pos + 0.1) idx = i; else break;
        }

        UpdateCountdown(pos, idx);

        if (idx != activeIndex)
        {
            if (activeIndex >= 0 && activeIndex < lineLabels.Count)
            {
                var (oldSung, oldRest) = lineSpans[activeIndex];
                oldSung.Text = "";
                oldRest.Text = lines[activeIndex].Text;
                oldRest.TextColor = Dim;
                _ = lineLabels[activeIndex].ScaleTo(1, 250);
            }
            activeIndex = idx;
            lastChars = -1;
            if (idx >= 0)
            {
                lineSpans[idx].rest.TextColor = White;
                _ = lineLabels[idx].ScaleTo(1.1, 250);
                _ = LyricsScroll.ScrollToAsync(lineLabels[idx], ScrollToPosition.Center, true);
            }
            else
            {
                _ = LyricsScroll.ScrollToAsync(0, 0, true);
            }
        }

        // заливка спетой части строки
        if (idx >= 0 && words != null && idx < words.Count)
        {
            var text = lines[idx].Text;
            int n = Math.Clamp(words[idx].CharsSung(pos), 0, text.Length);
            if (n != lastChars)
            {
                lastChars = n;
                var (sung, rest) = lineSpans[idx];
                sung.Text = text.Substring(0, n);
                rest.Text = text.Substring(n);
            }
        }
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
            // подпевки по скобкам в тексте отключены: скобки ставят не всегда, а время слов — лишь оценка
            Playback.SetBackSegments(t.Id, null);
        }
        catch
        {
            // без анализа просто подсвечиваем строки целиком
        }
    }

    void UpdatePlayIcon()
    {
        PlayButton.Source = player != null && player.IsPlaying ? "pause_icon.png" : "play_icon.png";
    }

    void OnPlayPause(object sender, EventArgs e) => Playback.Toggle();

    void OnBack10(object sender, EventArgs e) => player?.Seek(player.Position - 10);
    void OnFwd10(object sender, EventArgs e) => player?.Seek(player.Position + 10);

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

    void StyleModes()
    {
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
            b.BackgroundColor = on ? Accent : Colors.Transparent;
            b.TextColor = on ? Color.FromArgb("#0A0A0F") : Color.FromArgb("#C8C8D6");
        }
    }

    async void OnBack(object sender, EventArgs e) => await Shell.Current.GoToAsync("..");

    async void OnEditTrack(object sender, EventArgs e)
    {
        if (track == null) return;
        AppState.Current = track;
        await Shell.Current.GoToAsync("edit");
    }

    async void OnEditLyrics(object sender, EventArgs e)
    {
        if (track == null) return;
        AppState.Current = track;
        await Shell.Current.GoToAsync("lyrics");
    }

    async void OnDelete(object sender, EventArgs e)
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
}
