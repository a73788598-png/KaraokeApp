using KaraokeApp.Models;
using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class ProcessingPage : ContentPage
{
    static readonly Color Accent = Color.FromArgb("#FF3EA5");
    static readonly Color Pending = Color.FromArgb("#3A3A4A");

    readonly RingDrawable ring = new();
    readonly List<(Border icon, Label check, Label text)> rows = new();
    CancellationTokenSource cts;
    bool started;
    string[] names;
    double[] weights;

    public ProcessingPage()
    {
        InitializeComponent();
        Ring.Drawable = ring;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (started) return;
        started = true;

        var job = AppState.Job;
        if (job == null) { await Shell.Current.GoToAsync(".."); return; }

        if (!Prefs.QualityChosen)
        {
            var labels = new[] { "Авто", "Низкое — быстро, без подпевок", "Обычное — 2 нейросети", "Высокое — 3 нейросети (лучше всего)" };
            var pick = await DisplayActionSheet(
                "Качество обработки. От него зависит, сколько ждать. Поменять можно в Настройки → Качество медиафайлов",
                null, null, labels);
            int k = Array.IndexOf(labels, pick);
            Prefs.Quality = k switch { 1 => "low", 2 => "mid", 3 => "high", _ => "auto" };
        }
        string mode = Prefs.ResolveMode();
        AppState.ActiveMode = mode;
        bool neural = mode == "neural";
        names = new[]
        {
            neural && !ModelManager.AllReady ? "Скачиваем нейросети и загружаем трек" : "Загружаем трек",
            "Выделяем вокал и чистую музыку",
            neural ? "Отделяем подпевки (караоке-нейросеть)" : "Подпевки (только в режиме «Нейросеть»)",
            "Собираем минус",
            "Ищем синхронный текст"
        };
        weights = neural ? new[] { 0.05, 0.60, 0.24, 0.06, 0.05 } : new[] { 0.3, 0.45, 0.02, 0.15, 0.08 };

        var title = string.IsNullOrWhiteSpace(job.Title) ? "Ваш трек" : job.Title;
        CoverLetter.Text = CoverPalette.Initial(title);
        Cover.BackgroundColor = CoverPalette.For(title + job.Artist);
        ModeLabel.Text = neural ? (Prefs.LightNeural ? "Режим: нейросеть · первый результат за 5–8 минут, затем доработка в фоне" : "Режим: нейросеть · обычно 8–20 минут") : "Режим: быстрый · меньше минуты";
        started_at = DateTime.Now;
        DeviceDisplay.Current.KeepScreenOn = true;
        BuildStages();
        SetProgress(0, 0);

        Migration.Pause(true);
        cts = new CancellationTokenSource();
        BgJob.Start("make", "Отделяем подпевки", title, () => { try { cts?.Cancel(); } catch { } });
        var bgProblem = BgJob.TakeProblem();
        if (bgProblem != null) // окно не показываем: всё видно в Debug settings
        {
            Preferences.Set("last_bg_problem", KaraokeApp.Services.Dbg.Redact(DateTime.Now.ToString("dd.MM HH:mm ") + bgProblem));
            KaraokeApp.Services.Dbg.Log("фон", bgProblem);
        }
        _ = LoadCover(job, cts.Token);
        try
        {
            var item = await Separator.RunAsync(job, mode,
                (stage, p) =>
                {
                    double tot = 0;
                    for (int i = 0; i < stage && i < weights.Length; i++) tot += weights[i];
                    if (stage < weights.Length) tot += weights[stage] * Math.Clamp(p, 0, 1);
                    BgJob.Update(tot, null, $"{title} · {(int)(tot * 100)}%");
                    MainThread.BeginInvokeOnMainThread(() => SetProgress(stage, p));
                }, cts.Token);
            BgJob.End("make", true);
            AppState.Job = null;
            AppState.Current = item;
            Migration.Pause(false);
            await Shell.Current.GoToAsync("../player");
        }
        catch (OperationCanceledException)
        {
            BgJob.End("make", false);
            Migration.Pause(false);
            DeviceDisplay.Current.KeepScreenOn = false;
        }
        catch (Exception ex)
        {
            BgJob.End("make", false);
            Migration.Pause(false);
            DeviceDisplay.Current.KeepScreenOn = false;
            await DisplayAlert("Не удалось обработать трек", ex.Message, "OK");
            await Shell.Current.GoToAsync("..");
        }
        DeviceDisplay.Current.KeepScreenOn = false;
    }

    async Task LoadCover(ProcessingJob job, CancellationToken ct)
    {
        try
        {
            var bytes = job.CoverBytes ?? await CoverArt.FindAsync(job.Title, job.Artist, ct);
            if (bytes == null) return;
            job.CoverBytes = bytes;
            CoverImage.Source = ImageSource.FromStream(() => new MemoryStream(bytes));
        }
        catch { }
    }

    void BuildStages()
    {
        Stages.Children.Clear();
        rows.Clear();
        foreach (var n in names)
        {
            var check = new Label
            {
                Text = "✓", FontSize = 12, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#0A0A0F"),
                HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center, IsVisible = false
            };
            var icon = new Border
            {
                WidthRequest = 20, HeightRequest = 20, StrokeThickness = 2, Stroke = Pending,
                BackgroundColor = Colors.Transparent, StrokeShape = new Microsoft.Maui.Controls.Shapes.Ellipse(),
                Content = check, VerticalOptions = LayoutOptions.Center
            };
            var text = new Label { Text = n, FontSize = 15, TextColor = Color.FromArgb("#8A8AA0"), VerticalOptions = LayoutOptions.Center };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitionCollection(new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)), ColumnSpacing = 12 };
            row.Add(icon, 0);
            row.Add(text, 1);
            Stages.Children.Add(row);
            rows.Add((icon, check, text));
        }
    }

    int lastStage = -1;
    DateTime started_at;

    DateTime stage1Start;
    double stage1Elapsed()
    {
        // сколько займёт весь первый этап по его текущей скорости
        if (stage1Start == default) stage1Start = DateTime.Now;
        double el = (DateTime.Now - stage1Start).TotalSeconds;
        return el + MdxSeparator.EtaSeconds;
    }

    string EtaText(int stage, double total)
    {
        bool neural = (AppState.ActiveMode ?? Prefs.ResolveMode()) == "neural";
        double eta;
        if (neural && (stage == 1 || stage == 2))
        {
            if (MdxSeparator.EtaSeconds < 0) return "Нейросеть запускается, оцениваем время…";
            // доли этапов пропорциональны времени работы нейросетей — считаем по доле выполненного
            double done = (DateTime.Now - started_at).TotalSeconds;
            eta = total < 0.03 ? MdxSeparator.EtaSeconds + 120 : done / total * (1 - total) + 20;
        }
        else
        {
            double el = (DateTime.Now - started_at).TotalSeconds;
            if (total < 0.03 || el < 5) return neural ? (Prefs.LightNeural ? "Режим: нейросеть · первый результат за 5–8 минут, затем доработка в фоне" : "Режим: нейросеть · обычно 8–20 минут") : "Режим: быстрый";
            eta = el / total * (1 - total);
        }
        if (eta < 60) return "Осталось меньше минуты";
        return $"Осталось примерно {(int)Math.Ceiling(eta / 60)} мин";
    }

    void SetProgress(int stage, double p)
    {
        double total = 0;
        for (int i = 0; i < stage; i++) total += weights[i];
        total += weights[stage] * Math.Clamp(p, 0, 1);
        ring.Progress = (float)total;
        Ring.Invalidate();
        SubLabel.Text = $"{AppState.Job?.Title ?? ""} · {(int)(total * 100)}%";
        ModeLabel.Text = EtaText(stage, total);

        if (stage == lastStage && p < 1) return;
        lastStage = stage;
        for (int i = 0; i < rows.Count; i++)
        {
            var (icon, check, text) = rows[i];
            bool done = i < stage || (i == stage && p >= 1);
            bool active = !done && i == stage;
            icon.BackgroundColor = done ? Accent : Colors.Transparent;
            icon.Stroke = done || active ? Accent : Pending;
            check.IsVisible = done;
            text.TextColor = done ? Color.FromArgb("#C8C8D6") : active ? Color.FromArgb("#F4F4F8") : Color.FromArgb("#8A8AA0");
            icon.Opacity = 1;
            if (active) _ = Pulse(icon, i);
        }
    }

    async Task Pulse(VisualElement v, int index)
    {
        while (lastStage == index && !(cts?.IsCancellationRequested ?? true))
        {
            await v.FadeTo(0.35, 500);
            await v.FadeTo(1, 500);
        }
        v.Opacity = 1;
    }

    async void OnCancel(object sender, EventArgs e)
    {
        try
        {
            cts?.Cancel();
            await Shell.Current.GoToAsync("..");
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnCancel: " + ex.Message); }
    }

    protected override bool OnBackButtonPressed()
    {
        cts?.Cancel();
        return base.OnBackButtonPressed();
    }

    class RingDrawable : IDrawable
    {
        public float Progress;

        public void Draw(ICanvas canvas, RectF r)
        {
            float pad = 4;
            var box = new RectF(r.X + pad, r.Y + pad, r.Width - 2 * pad, r.Height - 2 * pad);
            canvas.StrokeSize = 6;
            canvas.StrokeColor = Color.FromArgb("#1E1E29");
            canvas.DrawEllipse(box);
            if (Progress <= 0) return;
            canvas.StrokeColor = Accent;
            canvas.StrokeLineCap = LineCap.Round;
            float sweep = 360f * Math.Min(Progress, 0.999f);
            canvas.DrawArc(box, 90, 90 - sweep, true, false);
        }
    }
}
