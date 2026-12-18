using KaraokeApp.Audio;
using KaraokeApp.Models;
using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class LyricsPage : ContentPage
{
    TrackItem track;
    List<string> lines = new();
    readonly List<double> marks = new();
    StemPlayer player;
    IDispatcherTimer timer;

    public LyricsPage()
    {
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (track != null) return;
        track = AppState.Current;
        if (track == null) { _ = Shell.Current.GoToAsync(".."); return; }

        TrackLabel.Text = $"{track.Title} · {track.Artist}";
        var existing = LyricLine.ParseLrc(track.SyncedLyrics);
        TextEditor.Text = existing.Count > 0
            ? string.Join("\n", existing.Where(l => l.Text != "• • •").Select(l => l.Text))
            : track.PlainLyrics ?? "";
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        trCts?.Cancel();
        StopPlayer();
    }

    List<string> ReadLines() => (TextEditor.Text ?? "")
        .Replace("\r", "").Split('\n')
        .Select(l => l.Trim()).Where(l => l.Length > 0)
        .Select(l => l.Length > 500 ? l.Substring(0, 500) : l)   // защита от случайной вставки огромного текста
        .Take(2000).ToList();

    // номера строк (без пустых), с которых в тексте начинается новый блок после пустой строки
    HashSet<int> SectionStarts()
    {
        var set = new HashSet<int>();
        int n = 0; bool blank = false;
        foreach (var raw in (TextEditor.Text ?? "").Replace("\r", "").Split('\n'))
        {
            if (raw.Trim().Length == 0) { blank = true; continue; }
            if (blank && n > 0) set.Add(n);
            blank = false; n++;
        }
        return set;
    }

    string source = "user";

    async Task SaveAndClose(List<LyricLine> synced, bool exact = false)
    {
        track.SyncedLyrics = Lrc.Build(synced);
        track.OriginalLyrics = track.SyncedLyrics;
        track.ManualSync = exact;   // ручную разметку не трогаем
        track.LyricsSource = source;
        bool voiceAligned = exact || source == "user";   // уже подстроено по голосу — повторно не двигаем
        track.Refined = voiceAligned;
        track.RefineVersion = voiceAligned ? VocalTiming.RefineVersion : 0; // остальное плеер подстроит по голосу
        track.PlainLyrics = string.Join("\n", synced.Select(l => l.Text));
        Library.Save();
        try { await Shell.Current.GoToAsync(".."); }
        catch (Exception ex) { Dbg.Log("nav", ex.Message); }
    }

    async void OnAutoAlign(object sender, EventArgs e)
    {
        try
        {
            lines = ReadLines();
            if (lines.Count == 0) { await DisplayAlert("Нет текста", "Вставьте текст песни, по строке на каждую фразу.", "OK"); return; }
            SetBusy(true);
            try
            {
                // 1) ищем этот текст в интернете: если есть оригинал с таймингами — ставим его
                string original = null;
                try { original = await LyricsMatch.FindOriginalAsync(track, lines); } catch { }
                if (original != null)
                {
                    source = "lrclib";
                    await SaveAndClose(LyricLine.ParseLrc(original));
                    SetBusy(false);
                    return;
                }

                // 2) оригинала нет — подстраиваем ваш текст под голос
                var id = track.Id;
                var sections = SectionStarts();
                var auto = await Task.Run(() => LyricsAligner.Align(id, lines, sections));
                for (int i = 1; i < auto.Count; i++)
                    if (auto[i].Time <= auto[i - 1].Time) auto[i].Time = auto[i - 1].Time + 0.3;
                source = "user";
                await SaveAndClose(auto);
            }
            catch (Exception ex)
            {
                await DisplayAlert("Не получилось подстроить", ex.Message, "OK");
            }
            SetBusy(false);
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnAutoAlign: " + ex.Message); }
    }

    async void OnFindOnline(object sender, EventArgs e)
    {
        try
        {
            SetBusy(true);
            try
            {
                var found = await LrcLib.SearchAsync($"{track.Artist} {track.Title}".Trim());
                var best = found.FirstOrDefault(r => r.HasSynced && Math.Abs(r.Duration - track.Duration) < 6)
                           ?? found.FirstOrDefault(r => r.HasSynced);
                if (best == null)
                {
                    await DisplayAlert("Не нашли", "Готового синхронного текста нет. Вставьте текст сами и нажмите «Подстроить».", "OK");
                }
                else
                {
                    source = "lrclib";
                    await SaveAndClose(LyricLine.ParseLrc(best.SyncedLyrics));
                }
            }
            catch (Exception ex)
            {
                await DisplayAlert("Ошибка поиска", ex.Message, "OK");
            }
            SetBusy(false);
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnFindOnline: " + ex.Message); }
    }

    CancellationTokenSource trCts;

    async void OnTranscribe(object sender, EventArgs e)
    {
        try
        {
            if (!GeminiBack.Enabled) { await DisplayAlert("Gemini недоступен", "Нет связи с сервером Gemini.", "OK"); return; }
            if (!string.IsNullOrWhiteSpace(TextEditor.Text) &&
                !await DisplayAlert("Заменить текст?", "ИИ послушает трек (около 2 минут) и заменит текст в окне своим. Продолжить?", "Да", "Отмена")) return;
            trCts?.Cancel();
            trCts = new CancellationTokenSource();
            SetBusy(true);
            try
            {
                var text = await GeminiBack.TranscribeAsync(track, trCts.Token);
                TextEditor.Text = text;
                await DisplayAlert("Готово", "Текст вставлен. Проверьте его и нажмите «Сохранить и синхронизировать».", "OK");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                await DisplayAlert("Не получилось", ex.Message, "OK");
            }
            SetBusy(false);
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnTranscribe: " + ex.Message); }
    }

    void SetBusy(bool on)
    {
        Busy.IsVisible = Busy.IsRunning = on;
        EditPanel.IsEnabled = !on;
    }

    // ----- ручная синхронизация -----

    async void OnManualSync(object sender, EventArgs e)
    {
        try
        {
            lines = ReadLines();
            if (lines.Count == 0) { await DisplayAlert("Нет текста", "Сначала вставьте текст песни.", "OK"); return; }
            marks.Clear();
            Playback.Pause(); // общий плеер на паузу, чтобы не играли два трека
            try
            {
                player = new StemPlayer(Library.LeadPath(track.Id), Library.BackPath(track.Id), Library.MusicPath(track.Id));
            }
            catch (Exception ex)
            {
                await DisplayAlert("Не удалось открыть трек", ex.Message, "OK");
                return;
            }
            EditPanel.IsVisible = false;
            SyncPanel.IsVisible = true;
            UpdateSync();
            player.Play();
            timer = Dispatcher.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(200);
            timer.Tick += (_, _) => SyncTime.Text = CoverPalette.Time(player?.Position ?? 0);
            timer.Start();
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnManualSync: " + ex.Message); }
    }

    void UpdateSync()
    {
        int i = marks.Count;
        SyncCounter.Text = $"Строка {Math.Min(i + 1, lines.Count)} из {lines.Count}";
        SyncPrev.Text = i > 0 ? lines[i - 1] : "";
        SyncCurrent.Text = i < lines.Count ? lines[i] : "";
        SyncNext.Text = i + 1 < lines.Count ? lines[i + 1] : "";
    }

    async void OnTap(object sender, EventArgs e)
    {
        try { await OnTapCore(); }
        catch (Exception ex) { Dbg.Log("синхронизация", "тап: " + ex.Message); }
    }

    async Task OnTapCore()
    {
        if (player == null || marks.Count >= lines.Count) return;
        marks.Add(Math.Max(0, player.Position - 0.25)); // поправка на время реакции
        if (marks.Count == lines.Count)
        {
            var synced = lines.Select((t, i) => new LyricLine { Time = marks[i], Text = t }).ToList();
            StopPlayer();
            await SaveAndClose(synced, exact: true);
            return;
        }
        UpdateSync();
    }

    void OnUndo(object sender, EventArgs e)
    {
        if (player == null || marks.Count == 0) return;
        double t = marks[^1];
        marks.RemoveAt(marks.Count - 1);
        player.Seek(Math.Max(0, t - 3));
        UpdateSync();
    }

    void OnCancelSync(object sender, EventArgs e)
    {
        StopPlayer();
        SyncPanel.IsVisible = false;
        EditPanel.IsVisible = true;
    }

    void StopPlayer()
    {
        timer?.Stop();
        timer = null;
        player?.Dispose();
        player = null;
    }

    async void OnBack(object sender, EventArgs e) { try { await Shell.Current.GoToAsync(".."); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }
}
