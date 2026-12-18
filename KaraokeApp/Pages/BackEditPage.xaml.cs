using KaraokeApp.Audio;
using KaraokeApp.Models;
using KaraokeApp.Services;

namespace KaraokeApp.Pages;

/// <summary>
/// Редактор подпевок: звучит оригинал, виден весь текст и точное время (м:сс:сс — сотые доли секунды).
/// Список по умолчанию — то, что нашла нейросеть и отметки; «Сбросить» возвращает его.
/// </summary>
public partial class BackEditPage : ContentPage
{
    TrackItem track;
    List<LyricLine> lines = new();
    List<(double s, double e)> segs = new();
    readonly List<Label> labels = new();
    readonly List<Border> boxes = new();
    IDispatcherTimer timer;
    bool dragging, ready;
    double? pending;
    int curLine = -1, sel = -1;
    bool fitting;
    DateTime fitStart;
    CancellationTokenSource fitCts;
    List<LyricLine> fitOld;
    string prevMode;
    double[] prevVol;
    // правки живут только здесь, пока не нажата «Готово»
    List<LyricLine> origLines;
    List<(double s, double e)> origSegs = new();
    string origLyricsStr;
    bool dirty, segsEdited, resetFlag, linesChanged, allowExit, committed, asking;

    public BackEditPage()
    {
        InitializeComponent();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (ready) return;
        track = AppState.Current;
        if (track == null) { _ = Shell.Current.GoToAsync(".."); return; }
        try
        {
            if (Playback.Track?.Id != track.Id || Playback.Player == null)
                await Playback.OpenAsync(track);
        }
        catch (Exception ex)
        {
            _ = DisplayAlert("Не удалось открыть трек", ex.Message, "OK");
            _ = Shell.Current.GoToAsync("..");
            return;
        }
        ready = true;
        Playback.HoldQueue = true;   // в конце трека не переходим на следующий

        // пока редактируем — звучит оригинал целиком, без подмены голоса подпевками
        prevMode = Playback.Mode;
        prevVol = Playback.Volumes.ToArray();
        Playback.Mode = "original";
        for (int i = 0; i < 3; i++) Playback.Volumes[i] = 100;
        Playback.Reapply();
        Playback.SetBackSegments(track.Id, Array.Empty<(double, double)>());

        lines = LyricLine.ParseLrc(track.SyncedLyrics);
        PosSlider.Maximum = Math.Max(1, Playback.Player?.Duration ?? 1);
        segs = await LoadSegsAsync(false);
        BuildLines();
        RefreshAll();
        UndoFitBtn.IsEnabled = track.SyncedBackup != null;
        origLines = lines.ToList();
        origSegs = segs.ToList();
        origLyricsStr = track.SyncedLyrics;
        Shell.Current.Navigating += OnNavigating;

        timer = Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(80);
        timer.Tick += (_, _) => Tick();
        timer.Start();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        timer?.Stop();
        fitCts?.Cancel();
        if (Shell.Current != null) Shell.Current.Navigating -= OnNavigating;
        Playback.HoldQueue = false;
        if (!ready) return;
        ready = false;
        if (prevMode != null)
        {
            Playback.Mode = prevMode;
            for (int i = 0; i < 3; i++) Playback.Volumes[i] = prevVol[i];
            Playback.Reapply();
        }
        Playback.SetBackSegments(track.Id, VocalTiming.MergeSegs(committed ? segs : origSegs));
    }

    /// <summary>Подпевки по умолчанию (нейросеть + отметки) либо уже сохранённый ручной список.</summary>
    async Task<List<(double s, double e)>> LoadSegsAsync(bool forceDefault)
    {
        var t = track;
        if (!forceDefault && t.BackTimes != null) return VocalTiming.ParseTimes(t.BackTimes);
        return await Task.Run(() =>
        {
            try
            {
                var ls = LyricLine.ParseLrc(t.SyncedLyrics);
                var voice = VocalTiming.Load(t.Id);
                var w = VocalTiming.Words(ls, voice);
                bool[] auto = null;
                if (t.AiBackDone && t.AiBackLines == ls.Count)
                {
                    auto = new bool[ls.Count];
                    foreach (var i in GeminiBack.Parse(t.AiBack)) if (i >= 0 && i < auto.Length) auto[i] = true;
                }
                var marks = forceDefault ? new Dictionary<int, bool>() : VocalTiming.ParseMarks(t.BackMarks);
                return VocalTiming.AllBackSegments(ls, w, marks, auto, out _, false);
            }
            catch { return new List<(double s, double e)>(); }
        });
    }

    void BuildLines()
    {
        LinesStack.Children.Clear();
        labels.Clear(); boxes.Clear();
        for (int i = 0; i < lines.Count; i++)
        {
            int idx = i;
            var text = string.IsNullOrWhiteSpace(lines[i].Text) ? "…" : lines[i].Text;
            var lab = new Label
            {
                Text = text, FontSize = 17, LineBreakMode = LineBreakMode.WordWrap,
                FontAttributes = text.Contains('(') ? FontAttributes.Italic : FontAttributes.None
            };
            var tm = new Label { Text = VocalTiming.FormatTime(lines[i].Time), FontSize = 11, TextColor = Color.FromArgb("#8A8A99"), VerticalOptions = LayoutOptions.Center };
            var g = new Grid { ColumnDefinitions = { new ColumnDefinition(62), new ColumnDefinition(GridLength.Star) } };
            tm.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => { Playback.Player?.Seek(Math.Max(0, lines[idx].Time)); }) });
            g.Add(tm, 0); g.Add(lab, 1);
            var b = new Border { Padding = new Thickness(8, 6), StrokeThickness = 0, Content = g };
            b.StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 };
            b.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(() => { sel = idx; StyleLines(); PendingLabel.Text = $"Выбрана строка {idx + 1}. Найдите момент, когда её поют, и нажмите «поётся сейчас»."; })
            });
            LinesStack.Children.Add(b);
            labels.Add(lab); boxes.Add(b);
        }
        curLine = -1;
    }

    bool LineInSeg(int i)
    {
        var (a, b) = VocalTiming.LineSpan(lines, i);
        return VocalTiming.LineIsBack(segs, a, b);
    }

    /// <summary>Строка с подпевкой закрашивается целиком (как в плеере).</summary>
    Brush BackBrush(int i) => LineInSeg(i)
        ? new SolidColorBrush(Color.FromArgb("#4A3C8F"))
        : new SolidColorBrush(Colors.Transparent);

    void StyleLines()
    {
        for (int i = 0; i < labels.Count; i++)
        {
            bool back = LineInSeg(i), cur = i == curLine;
            boxes[i].Background = BackBrush(i);
            boxes[i].Stroke = i == sel ? Color.FromArgb("#FF5A5F") : Colors.Transparent;
            boxes[i].StrokeThickness = i == sel ? 1.5 : 0;
            labels[i].TextColor = cur ? Color.FromArgb("#FF5A5F") : (back ? Color.FromArgb("#C9BEFF") : Color.FromArgb("#B8B8C6"));
        }
    }

    void RefreshAll()
    {
        StyleLines();
        SegStack.Children.Clear();
        SegHeader.Text = $"СПИСОК ПОДПЕВОК ({segs.Count})";
        if (segs.Count == 0)
            SegStack.Children.Add(new Label { Text = "Подпевок нет. Отметьте их кнопками выше.", FontSize = 12, TextColor = Color.FromArgb("#8A8A99") });
        for (int i = 0; i < segs.Count; i++)
        {
            int idx = i;
            var sg = segs[i];
            var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(44), new ColumnDefinition(44) } };
            var lab = new Label
            {
                Text = $"{VocalTiming.FormatTime(sg.s)}  —  {VocalTiming.FormatTime(sg.e)}",
                FontSize = 15, VerticalOptions = LayoutOptions.Center, TextColor = Color.FromArgb("#C9BEFF")
            };
            lab.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await EditSeg(idx)) });
            var play = new Button { Text = "▶", FontSize = 14, Padding = 0, HeightRequest = 36, BackgroundColor = Colors.Transparent, TextColor = Color.FromArgb("#B8B8C6") };
            play.Clicked += (_, _) => { Playback.Player?.Seek(Math.Max(0, segs[idx].s - 1)); if (Playback.Player?.IsPlaying == false) Playback.Toggle(); };
            var del = new Button { Text = "✕", FontSize = 14, Padding = 0, HeightRequest = 36, BackgroundColor = Colors.Transparent, TextColor = Color.FromArgb("#E57373") };
            del.Clicked += (_, _) => { segs.RemoveAt(idx); SaveAll(); };
            row.Add(lab, 0); row.Add(play, 1); row.Add(del, 2);
            SegStack.Children.Add(row);
        }
    }

    void SaveAll()
    {
        segs = VocalTiming.MergeSegs(segs);
        segsEdited = true;
        dirty = true;
        RefreshAll();
    }

    async Task EditSeg(int idx)
    {
        var sg = segs[idx];
        var res = await DisplayPromptAsync("Подпевка", "Начало — конец в формате м:сс:сс (сотые доли секунды), например 0:45:20 - 0:48:75",
            "Сохранить", "Отмена", initialValue: $"{VocalTiming.FormatTime(sg.s)} - {VocalTiming.FormatTime(sg.e)}");
        if (res == null) return;
        var ab = res.Split(new[] { '-', '–', '—' }, StringSplitOptions.RemoveEmptyEntries);
        double a = ab.Length == 2 ? VocalTiming.ParseTime(ab[0]) : -1;
        double b = ab.Length == 2 ? VocalTiming.ParseTime(ab[1]) : -1;
        if (a < 0 || b <= a) { await DisplayAlert("Не понял", "Нужно два времени через тире: начало меньше конца.", "OK"); return; }
        segs[idx] = (a, b);
        SaveAll();
    }

    void Tick()
    {
        var p = Playback.Player;
        if (p == null) return;
        double pos = p.Position;
        TimeLabel.Text = VocalTiming.FormatTime(pos);
        if (fitting) { var el = DateTime.Now - fitStart; PendingLabel.Text = $"Gemini слушает трек… {(int)el.TotalMinutes}:{el.Seconds:00}. Обычно около 2 минут, не закрывайте экран."; }
        if (!dragging) PosSlider.Value = Math.Min(PosSlider.Maximum, pos);
        PlayBtn.Text = p.IsPlaying ? "Пауза" : "Играть";
        int c = -1;
        for (int i = 0; i < lines.Count; i++) { if (lines[i].Time <= pos + 0.05) c = i; else break; }
        if (c != curLine)
        {
            curLine = c;
            StyleLines();
            if (c >= 0 && c < boxes.Count) _ = LinesScroll.ScrollToAsync(boxes[c], ScrollToPosition.Center, true);
        }
    }

    /// <summary>Сдвигает строки с номера from на delta секунд (сохранится по «Готово»).</summary>
    void ShiftLines(int from, double delta)
    {
        if (lines.Count == 0 || from < 0 || from >= lines.Count) return;
        for (int j = from; j < lines.Count; j++)
            lines[j] = new LyricLine { Time = Math.Max(0, lines[j].Time + delta), Text = lines[j].Text };
        for (int j = 1; j < lines.Count; j++)
            if (lines[j].Time < lines[j - 1].Time + 0.05) lines[j] = new LyricLine { Time = lines[j - 1].Time + 0.05, Text = lines[j].Text };
        linesChanged = dirty = true;
        UndoFitBtn.IsEnabled = true;
        Haptic.Tap();
        BuildLines();
        RefreshAll();
    }

    /// <summary>
    /// Пересчитывает время строк по основному голосу, не считая подпевки: строки-подпевки
    /// (по вашему списку) не участвуют в подгонке и встают между соседними по прежнему отступу.
    /// </summary>
    async void OnFitLocal(object s, EventArgs e)
    {
        try
        {
            if (fitting || FitBar.IsVisible || lines.Count < 3) return;
            if (!await DisplayAlert("Подогнать текст?", "Время строк пересчитается по основному голосу, подпевки в расчёт не пойдут. Прежний вариант можно вернуть кнопкой «Вернуть как было».", "Подогнать", "Отмена")) return;
            PendingLabel.Text = "Подгоняю…";
            var snapshot = lines.ToList();
            var back = Enumerable.Range(0, snapshot.Count).Select(LineInSeg).ToArray();
            string id = track.Id;
            List<LyricLine> fitted;
            try
            {
                fitted = await Task.Run(() =>
                {
                    var mainIdx = Enumerable.Range(0, snapshot.Count).Where(i => !back[i]).ToList();
                    if (mainIdx.Count < 3) return null;
                    var texts = mainIdx.Select(i => snapshot[i].Text ?? "").ToList();
                    var al = LyricsAligner.Align(id, texts, null, default, true);
                    if (al.Count != mainIdx.Count) return null;
                    var nt = snapshot.Select(l => l.Time).ToArray();
                    var newMain = new Dictionary<int, double>();
                    for (int k = 0; k < mainIdx.Count; k++) newMain[mainIdx[k]] = al[k].Time;
                    int prevMain = -1;
                    for (int i = 0; i < snapshot.Count; i++)
                    {
                        if (!back[i]) { nt[i] = newMain[i]; prevMain = i; continue; }
                        if (prevMain >= 0) nt[i] = newMain[prevMain] + (snapshot[i].Time - snapshot[prevMain].Time);
                        else { int nm = Enumerable.Range(i, snapshot.Count - i).FirstOrDefault(j => !back[j], -1); nt[i] = nm >= 0 ? Math.Max(0, newMain[nm] - (snapshot[nm].Time - snapshot[i].Time)) : snapshot[i].Time; }
                    }
                    for (int i = 1; i < nt.Length; i++) if (nt[i] < nt[i - 1] + 0.05) nt[i] = nt[i - 1] + 0.05;
                    return snapshot.Select((l, i) => new LyricLine { Time = nt[i], Text = l.Text }).ToList();
                });
            }
            catch (Exception ex) { await DisplayAlert("Не получилось", ex.Message, "OK"); PendingLabel.Text = ""; return; }
            if (fitted == null) { PendingLabel.Text = "Не хватает строк основного голоса для подгонки."; return; }
            lines = fitted;
            linesChanged = dirty = true;
            UndoFitBtn.IsEnabled = true;
            Haptic.Press();
            BuildLines();
            RefreshAll();
            PendingLabel.Text = "Текст подогнан. Послушайте; если стало хуже — «Вернуть как было». Сохранится по «Готово».";
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnFitLocal: " + ex.Message); }
    }

    /// <summary>Gemini слушает трек и называет время каждой строки; результат сначала показывается, сохранить — по кнопке.</summary>
    async void OnFit(object s, EventArgs e)
    {
        try
        {
            if (fitting || FitBar.IsVisible || lines.Count < 3) return;
            if (!GeminiBack.Enabled) { await DisplayAlert("Нужен Gemini", "Включите Gemini в «Настройках» (или вставьте свой ключ).", "OK"); return; }
            if (!await DisplayAlert("Подогнать по голосу?", "Gemini послушает трек и расставит время строк. Это займёт около 2 минут — оставайтесь на этом экране. Потом можно будет сохранить результат или отменить.", "Начать", "Отмена")) return;
            fitting = true; fitStart = DateTime.Now; FitBtn.IsEnabled = false;
            fitCts = new CancellationTokenSource();
            var snapshot = lines.ToList();
            Services.Dbg.Log("подгонка", "Gemini: старт, строк " + snapshot.Count);
            PendingLabel.Text = "Готовлю голос для Gemini…";
            var tick = Dispatcher.CreateTimer();
            tick.Interval = TimeSpan.FromSeconds(1);
            tick.Tick += (_, _) => { if (fitting) PendingLabel.Text = $"Gemini слушает трек… {(int)(DateTime.Now - fitStart).TotalSeconds} с (до ~2 мин)"; };
            tick.Start();
            try
            {
                var res = await GeminiBack.AlignAsync(track, snapshot, fitCts.Token);
                Services.Dbg.Log("подгонка", "Gemini: готово");
                fitOld = snapshot;
                lines = res;
                BuildLines();
                RefreshAll();
                FitBar.IsVisible = true;
                PendingLabel.Text = "Готово. Послушайте начало и пару мест в середине и в конце.";
                Haptic.Press();
            }
            catch (OperationCanceledException) { PendingLabel.Text = "Отменено."; }
            catch (Exception ex)
            {
                Services.Dbg.Log("подгонка", "Gemini: ошибка " + ex);
                PendingLabel.Text = "Не получилось: " + ex.Message;
                await DisplayAlert("Gemini не справился", ex.Message + "\n\nМожно нажать «Быстро, без Gemini».", "OK");
            }
            fitting = false; FitBtn.IsEnabled = true; tick.Stop();
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnFit: " + ex.Message); }
    }

    void OnSaveFit(object s, EventArgs e)
    {
        if (fitOld == null) return;
        fitOld = null;
        linesChanged = dirty = true;
        UndoFitBtn.IsEnabled = true;
        FitBar.IsVisible = false;
        PendingLabel.Text = "Принято. Чтобы сохранить, нажмите «Готово».";
        Haptic.Press();
    }

    void OnCancelFit(object s, EventArgs e)
    {
        if (fitOld != null) lines = fitOld;
        fitOld = null;
        FitBar.IsVisible = false;
        BuildLines();
        RefreshAll();
        PendingLabel.Text = "Оставил прежнее время.";
    }

    void OnUndoFit(object s, EventArgs e)
    {
        if (linesChanged)
        {
            lines = origLines.ToList();
            linesChanged = false;
            PendingLabel.Text = "Вернул текст, как он был при входе.";
        }
        else if (track.SyncedBackup != null)
        {
            lines = LyricLine.ParseLrc(track.SyncedBackup);
            linesChanged = dirty = true;
            PendingLabel.Text = "Вернул текст, как он был до прошлой подгонки. Сохранится по «Готово».";
        }
        else return;
        FitBar.IsVisible = false; fitOld = null;
        BuildLines();
        RefreshAll();
    }

    void OnSyncLine(object s, EventArgs e)
    {
        var p = Playback.Player;
        if (p == null || sel < 0 || sel >= lines.Count) { _ = DisplayAlert("Выберите строку", "Сначала нажмите на строку в тексте — она обведётся. Потом найдите момент, когда её поют, и нажмите эту кнопку.", "OK"); return; }
        double d = p.Position - lines[sel].Time;
        if (Math.Abs(d) < 0.03) { PendingLabel.Text = "Строка уже стоит ровно здесь — перемотайте туда, где её реально поют."; return; }
        ShiftLines(sel, d);
        PendingLabel.Text = $"Строка {sel + 1} встала на {VocalTiming.FormatTime(p.Position)}, остальные ниже сдвинуты на {d:+0.00;-0.00} с.";
    }

    void OnShiftBack(object s, EventArgs e) => ShiftLines(0, -0.1);
    void OnShiftFwd(object s, EventArgs e) => ShiftLines(0, 0.1);

    void OnDragStarted(object s, EventArgs e) => dragging = true;
    void OnDragCompleted(object s, EventArgs e) { dragging = false; Playback.Player?.Seek(PosSlider.Value); }
    void OnPlay(object s, EventArgs e) => Playback.Toggle();
    void Jump(double d) { var p = Playback.Player; if (p != null) p.Seek(Math.Clamp(p.Position + d, 0, p.Duration)); }
    void OnBack5(object s, EventArgs e) => Jump(-5);
    void OnBack1(object s, EventArgs e) => Jump(-1);
    void OnFwd1(object s, EventArgs e) => Jump(1);
    void OnFwd5(object s, EventArgs e) => Jump(5);

    void OnMarkStart(object s, EventArgs e)
    {
        var p = Playback.Player; if (p == null) return;
        pending = p.Position;
        PendingLabel.Text = $"Начало: {VocalTiming.FormatTime(pending.Value)}. Теперь дойдите до конца подпевки и нажмите «заканчивается».";
        Haptic.Tap();
    }

    async void OnMarkEnd(object s, EventArgs e)
    {
        try
        {
            var p = Playback.Player; if (p == null) return;
            if (pending == null) { await DisplayAlert("Сначала начало", "Нажмите «Подпевка начинается здесь» в нужном месте.", "OK"); return; }
            double end = p.Position;
            if (end <= pending.Value + 0.05) { await DisplayAlert("Конец раньше начала", "Конец должен быть позже начала.", "OK"); return; }
            segs.Add((pending.Value, end));
            PendingLabel.Text = $"Добавлено: {VocalTiming.FormatTime(pending.Value)} — {VocalTiming.FormatTime(end)}";
            pending = null;
            Haptic.Press();
            SaveAll();
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnMarkEnd: " + ex.Message); }
    }

    async void OnReset(object s, EventArgs e)
    {
        try
        {
            if (!await DisplayAlert("Сбросить подпевки?", "Список вернётся к тому, что нашла нейросеть. Ваши правки пропадут.", "Сбросить", "Отмена")) return;
            resetFlag = true; segsEdited = false; dirty = true;
            try { segs = await LoadSegsAsync(true); }
            catch (Exception ex) { KaraokeApp.Services.Dbg.Log("подпевки", "сброс: " + ex.Message); PendingLabel.Text = "Не получилось сбросить: " + ex.Message; return; }
            pending = null;
            PendingLabel.Text = "Сброшено до значений по умолчанию. Сохранится по «Готово».";
            RefreshAll();
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnReset: " + ex.Message); }
    }

    /// <summary>Записывает все правки в трек.</summary>
    void ApplySave()
    {
        if (linesChanged)
        {
            track.SyncedBackup = origLyricsStr;
            track.SyncedLyrics = Lrc.Build(lines);
            track.Refined = true;
            track.RefineVersion = VocalTiming.RefineVersion;
        }
        if (segsEdited) track.BackTimes = VocalTiming.FormatTimes(segs);   // непустое значение = ручной список вместо автоматики
        else if (resetFlag) { track.BackTimes = null; track.BackMarks = null; }
        _ = Task.Run(Library.Save);
        committed = true;
        dirty = false;
    }

    async Task Leave()
    {
        allowExit = true;
        try { await Shell.Current.GoToAsync(".."); }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); }
    }

    /// <summary>Выход любым способом: если есть несохранённые правки — спрашиваем.</summary>
    async Task TryExit()
    {
        if (asking) return;
        if (!dirty) { await Leave(); return; }
        asking = true;
        var ch = await DisplayActionSheet("Выйти из редактора?", "Продолжить править", null, "Сохранить и выйти", "Выйти без сохранения");
        asking = false;
        if (ch == "Сохранить и выйти") { ApplySave(); await Leave(); }
        else if (ch == "Выйти без сохранения") await Leave();
    }

    void OnNavigating(object sender, ShellNavigatingEventArgs e)
    {
        if (allowExit || !dirty || !ready) return;
        if ((e.Source is ShellNavigationSource.Pop or ShellNavigationSource.PopToRoot or ShellNavigationSource.Remove) && e.CanCancel)
        {
            e.Cancel();
            _ = TryExit();
        }
    }

    protected override bool OnBackButtonPressed()
    {
        _ = TryExit();
        return true;
    }

    async void OnDone(object s, EventArgs e)
    {
        try
        {
            KaraokeApp.Services.Dbg.Log("подпевки", "нажато «Готово»" + (dirty ? " (есть правки)" : " (правок нет)"));
            try { if (dirty) ApplySave(); }
            catch (Exception ex) { KaraokeApp.Services.Dbg.Log("подпевки", "сохранение: " + ex.Message); await DisplayAlert("Не удалось сохранить", ex.Message, "OK"); return; }
            await Leave();
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnDone: " + ex.Message); }
    }

    async void OnBack(object s, EventArgs e) { try { await TryExit(); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }
}
