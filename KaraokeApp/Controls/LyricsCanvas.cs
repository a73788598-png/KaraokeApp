using KaraokeApp.Models;
using KaraokeApp.Services;

namespace KaraokeApp.Controls;

/// <summary>
/// Текст песни, нарисованный напрямую на холсте: прокрутка, масштаб и заливка считаются
/// на каждом кадре экрана (60–120 Гц) и не вызывают перерасчёта разметки — поэтому плавно.
/// </summary>
public sealed class LyricsCanvas : GraphicsView, IDrawable
{
    static readonly Color Accent = Color.FromArgb("#FF3EA5");
    static readonly Color White = Color.FromArgb("#F4F4F8");
    static readonly Color Dim = Color.FromArgb("#8A8AA0");
    const float FontSize = 20f;
    const float LineH = 28f;      // высота одной визуальной строки
    const float Pad = 9f;         // отступ сверху и снизу строки текста

    sealed class Seg { public string Text; public int Start; public float[] Pre; }
    sealed class Item { public List<Seg> Segs = new(); public float Y, H; public float Act; public float GapS = -1, GapE = -1; public float GapY; }
    const float GapH = 40;
    static bool IsDots(string t) => (t ?? "").Trim() == "• • •";

    /// <summary>Длинная пауза внутри песни (после строки i до следующей > 9 с, без пустой строки с точками). Индексы строк НЕ меняются: место под точки резервируется внутри строки i.</summary>
    void FindGap(int i, out float gs, out float ge)
    {
        gs = ge = -1;
        if (i < 0 || i + 1 >= lines.Count) return;
        if (IsDots(lines[i].Text) || IsDots(lines[i + 1].Text)) return;
        double len = Math.Clamp((lines[i].Text ?? "").Length * 0.085, 2.5, 7);
        double s0 = lines[i].Time + len, e0 = lines[i + 1].Time;
        if (e0 - s0 >= 9) { gs = (float)s0; ge = (float)e0; }
    }

    /// <summary>Если сейчас идёт длинная пауза — время начала следующей строки, иначе -1 (для отсчёта 3-2-1).</summary>
    public double GapEndAt(double pos)
    {
        int idx = activeIdx;
        if (idx < 0) return -1;
        FindGap(idx, out var gs, out var ge);
        return gs >= 0 && pos >= gs && pos < ge ? ge : -1;
    }

    List<LyricLine> lines = new();
    List<VocalTiming.LineWords> words;
    readonly List<Item> items = new();
    float layoutW = -1;
    bool dirty = true;

    public Func<double> GetPos;
    public Func<bool> IsPlaying;
    public Action<double> OnSeek;
    /// <summary>Долгое нажатие: (нажатая строка, активная сейчас строка).</summary>
    public Action<int, int> OnLongPress;
    int activeAtStart = -1;
    double touchBegan;
    public int ActiveIndex => activeIdx;
    bool[] backFlags;
    public void SetBackLines(bool[] f) { backFlags = f; Invalidate(); }
    bool longFired;
    IDispatcherTimer holdTimer;
    int holdIdx = -1;

    float scrollY;
    bool scrollInit;
    double manualUntil;
    bool dragging, touching;
    float touchStartY, touchStartScroll, touchLastY;
    readonly System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
    double lastFrame, samplePos, sampleAt;
    bool settled;
    IDispatcherTimer timer;
    int activeIdx = -1;
    float W, H;

    public LyricsCanvas()
    {
        Drawable = this;
        StartInteraction += OnStart;
        DragInteraction += OnDrag;
        EndInteraction += OnEnd;
        CancelInteraction += OnCancel;
        Loaded += (_, _) => StartLoop();
        Unloaded += (_, _) => { timer?.Stop(); };
    }

    public void SetLines(List<LyricLine> l)
    {
        lines = l ?? new();
        words = null;
        items.Clear();
        dirty = true;
        scrollInit = false;
        activeIdx = -1;
        Invalidate();
    }

    public void SetWords(List<VocalTiming.LineWords> w) { words = w; Invalidate(); }

    void StartLoop()
    {
        if (timer == null)
        {
            timer = Dispatcher.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(8);
            timer.Tick += (_, _) =>
            {
                if (lines.Count == 0) return;
                if ((IsPlaying?.Invoke() ?? false) || !settled || touching) Invalidate();
            };
        }
        timer.Start();
    }

    /// <summary>Края прокрутки: первая строка по центру — выше нельзя, последняя по центру — ниже нельзя.</summary>
    float Clamp(float v)
    {
        if (items.Count == 0 || H <= 0) return v;
        float min = items[0].Y + items[0].H / 2 - H / 2;
        float max = items[^1].Y + items[^1].H / 2 - H / 2;
        return Math.Clamp(v, min, Math.Max(min, max));
    }

    // ---------- касания: прокрутка пальцем и нажатие на строку ----------

    void OnStart(object s, TouchEventArgs e)
    {
        var p = e.Touches.FirstOrDefault();
        touching = true; dragging = false; longFired = false;
        touchStartY = touchLastY = p.Y; touchStartScroll = scrollY; touchBegan = sw.Elapsed.TotalSeconds;
        holdIdx = -1; activeAtStart = activeIdx;
        float y0 = p.Y + scrollY;
        for (int i = 0; i < items.Count; i++)
            if (y0 >= items[i].Y && y0 < items[i].Y + items[i].H) { holdIdx = i; break; }
        holdTimer?.Stop();
        if (holdIdx >= 0 && OnLongPress != null)
        {
            holdTimer = Dispatcher.CreateTimer();
            holdTimer.Interval = TimeSpan.FromMilliseconds(450);
            holdTimer.IsRepeating = false;
            holdTimer.Tick += (_, _) =>
            {
                holdTimer.Stop();
                if (touching && !dragging && holdIdx >= 0) { longFired = true; touching = false; OnLongPress?.Invoke(holdIdx, activeAtStart); }
            };
            holdTimer.Start();
        }
    }

    void OnDrag(object s, TouchEventArgs e)
    {
        var p = e.Touches.FirstOrDefault();
        touchLastY = p.Y;
        if (!dragging && Math.Abs(p.Y - touchStartY) > 10) dragging = true;
        if (dragging)
        {
            scrollY = Clamp(touchStartScroll - (p.Y - touchStartY));
            manualUntil = sw.Elapsed.TotalSeconds + 3;
            settled = false;
        }
    }

    // Android может оборвать касание без EndInteraction — тогда «палец прижат» зависал навсегда и прокрутка за текстом замирала
    void OnCancel(object s, EventArgs e)
    {
        touching = false; dragging = false; longFired = false;
        holdTimer?.Stop();
    }

    void OnEnd(object s, TouchEventArgs e)
    {
        touching = false;
        holdTimer?.Stop();
        if (longFired) { longFired = false; return; }
        if (dragging) { dragging = false; return; }
        float y = touchStartY + scrollY;
        for (int i = 0; i < items.Count; i++)
            if (y >= items[i].Y && y < items[i].Y + items[i].H) { OnSeek?.Invoke(lines[i].Time + 0.01); return; }
    }

    // ---------- разметка: перенос по словам ----------

    void Layout(ICanvas c, float widthFull)
    {
        // запас под увеличение активной строки (до 1,08) — иначе увеличенный текст не влезает и сам переносится ещё раз
        float width = widthFull / 1.12f;
        items.Clear();
        float y = 0;
        var font = Microsoft.Maui.Graphics.Font.DefaultBold;
        for (int i = 0; i < lines.Count; i++)
        {
            var it = new Item { Y = y };
            string text = lines[i].Text ?? "";
            int start = 0;
            var cur = "";
            int curStart = 0;
            var parts = text.Split(' ');
            int pos = 0;
            foreach (var part in parts)
            {
                var test = cur.Length == 0 ? part : cur + " " + part;
                float w = c.GetStringSize(test, font, FontSize).Width;
                if (w > width && cur.Length > 0)
                {
                    it.Segs.Add(new Seg { Text = cur, Start = curStart });
                    cur = part;
                    curStart = pos;
                }
                else cur = test;
                pos += part.Length + 1;
            }
            it.Segs.Add(new Seg { Text = cur, Start = curStart });
            foreach (var sg in it.Segs)
            {
                sg.Pre = new float[sg.Text.Length + 1];
                for (int q = 1; q <= sg.Text.Length; q++)
                    sg.Pre[q] = c.GetStringSize(sg.Text.Substring(0, q), font, FontSize).Width;
            }
            it.H = Pad * 2 + it.Segs.Count * LineH;
            FindGap(i, out it.GapS, out it.GapE);
            if (it.GapS >= 0) { it.GapY = it.H; it.H += GapH; }
            y += it.H + 2;
            items.Add(it);
            start++;
        }
        layoutW = widthFull;
        dirty = false;
    }

    static Color Lerp(Color a, Color b, float t)
        => new(a.Red + (b.Red - a.Red) * t, a.Green + (b.Green - a.Green) * t, a.Blue + (b.Blue - a.Blue) * t, 1f);

    // ---------- рисование ----------

    public void Draw(ICanvas canvas, RectF rect)
    {
        W = rect.Width; H = rect.Height;
        if (lines.Count == 0 || W <= 0) return;
        if (dirty || Math.Abs(layoutW - W) > 1) Layout(canvas, W);

        double now = sw.Elapsed.TotalSeconds;
        float dt = (float)Math.Min(0.1, now - lastFrame);
        lastFrame = now;
        bool playing = IsPlaying?.Invoke() ?? false;

        // позиция: раз в 100 мс спрашиваем плеер, между опросами считаем по часам — без «ступенек»
        if (now - sampleAt > 0.1 || !playing) { samplePos = GetPos?.Invoke() ?? 0; sampleAt = now; }
        double pos = playing ? samplePos + (now - sampleAt) : samplePos;

        int idx = -1;
        for (int i = 0; i < lines.Count; i++) { if (lines[i].Time <= pos + 0.25) idx = i; else break; }
        activeIdx = idx;

        // цель прокрутки: активная строка по центру
        int ti = Math.Max(0, idx);
        float target = Clamp(items[ti].Y + items[ti].H / 2 - H / 2);
        if (!scrollInit) { scrollY = target; scrollInit = true; }
        if (touching && now - touchBegan > 8) touching = false;   // страховка от «залипшего» касания
        if (now >= manualUntil && !touching)
        {
            float k = 1 - (float)Math.Exp(-dt * 8);
            scrollY += (target - scrollY) * k;
            settled = Math.Abs(target - scrollY) < 0.3f;
            if (settled) scrollY = target;
        }
        else settled = false;

        var font = Microsoft.Maui.Graphics.Font.DefaultBold;
        canvas.Font = font;
        canvas.FontSize = FontSize;

        bool anyAnim = false;
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            float y = it.Y - scrollY;
            if (y + it.H < -30 || y > H + 30) continue;

            float goal = i == idx ? 1f : 0f;
            it.Act += (goal - it.Act) * Math.Min(1f, dt * 10f);
            if (Math.Abs(goal - it.Act) > 0.01f) anyAnim = true; else it.Act = goal;

            int dist = idx < 0 ? i + 1 : Math.Abs(i - idx);
            float alpha = i == idx ? 1f : Math.Max(0.35f, 0.9f - dist * 0.12f);
            var baseCol = Lerp(Dim, White, it.Act).WithAlpha(alpha);
            if (backFlags != null && i < backFlags.Length && backFlags[i])
                baseCol = Lerp(Dim, new Color(0.74f, 0.70f, 1f), it.Act).WithAlpha(alpha * 0.9f);   // подпевка — чуть фиолетовее
            float s = 1f + 0.08f * it.Act;

            canvas.SaveState();
            canvas.Translate(0, y + it.H / 2);
            canvas.Scale(s, s);
            canvas.Translate(0, -it.H / 2);

            if (IsDots(lines[i].Text))
            {
                // «• • •» (вступление, конец, пустая строка в тексте): те же три «заполняющихся» точки, что и в паузе внутри песни
                double ds = lines[i].Time;
                double de = i + 1 < lines.Count ? lines[i + 1].Time : ds + 6;
                double dp = i == idx && de > ds ? Math.Clamp((pos - ds) / (de - ds), 0, 1) : 0;
                for (int d = 0; d < 3; d++)
                {
                    float da = (float)Math.Clamp(dp * 3 - d, 0, 1);
                    canvas.FillColor = Lerp(Dim, Accent, da).WithAlpha((i == idx ? 0.45f : 0.3f) + 0.55f * da);
                    float r = 5f + (da > 0 && da < 1 ? 1.5f : 0);
                    canvas.FillCircle(12 + d * 22, Pad + LineH / 2, r);
                }
                if (i == idx) anyAnim = true;
                canvas.RestoreState();
                continue;
            }

            double frac = -1;
            if (i == idx && words != null && i < words.Count)
                frac = Math.Clamp(words[i].CharsSungF(pos), 0, (lines[i].Text ?? "").Length);

            for (int sIdx = 0; sIdx < it.Segs.Count; sIdx++)
            {
                var seg = it.Segs[sIdx];
                float sy = Pad + sIdx * LineH;
                float boxW = W * 2f;   // широкая рамка: перенос уже сделан в Layout, холст его не повторяет
                const float Big = 4000f;
                if (frac <= seg.Start)
                {
                    canvas.FontColor = baseCol;
                    canvas.DrawString(seg.Text, 0, sy, boxW, LineH, HorizontalAlignment.Left, VerticalAlignment.Center);
                    continue;
                }
                double within = Math.Min(frac - seg.Start, seg.Text.Length);
                if (within >= seg.Text.Length)
                {
                    // строка (или её часть после переноса) спета целиком
                    canvas.FontColor = Accent;
                    canvas.DrawString(seg.Text, 0, sy, boxW, LineH, HorizontalAlignment.Left, VerticalAlignment.Center);
                    continue;
                }
                int k = (int)Math.Floor(within);
                float x = seg.Pre[k] + (seg.Pre[k + 1] - seg.Pre[k]) * (float)(within - k);

                // Не спетое и спетое рисуются отдельно, без наложения: иначе у краёв букв остаётся белая кайма,
                // и «пара пикселей» (например, ножка буквы F) выглядит незакрашенной.
                canvas.SaveState();
                canvas.ClipRectangle(x, -Big, Big, 2 * Big);
                canvas.FontColor = baseCol;
                canvas.DrawString(seg.Text, 0, sy, boxW, LineH, HorizontalAlignment.Left, VerticalAlignment.Center);
                canvas.RestoreState();

                canvas.SaveState();
                canvas.ClipRectangle(-Big, -Big, x + Big, 2 * Big);   // слева запас: выступы букв за нулевую точку тоже красим
                canvas.FontColor = Accent;
                canvas.DrawString(seg.Text, 0, sy, boxW, LineH, HorizontalAlignment.Left, VerticalAlignment.Center);
                canvas.RestoreState();

                // мягкий край: красное плавно «забирает» белые буквы
                float[] fade = { 0.55f, 0.28f, 0.1f };
                for (int f = 0; f < fade.Length; f++)
                {
                    canvas.SaveState();
                    canvas.ClipRectangle(x + f * 5, -Big, 5, 2 * Big);
                    canvas.FontColor = Accent.WithAlpha(fade[f]);
                    canvas.DrawString(seg.Text, 0, sy, boxW, LineH, HorizontalAlignment.Left, VerticalAlignment.Center);
                    canvas.RestoreState();
                }
            }
            canvas.RestoreState();
        }
        // точки в длинной паузе: три точки по очереди «заполняются» до начала следующей строки
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            if (it.GapS < 0 || i != idx || pos < it.GapS || pos >= it.GapE) continue;
            float y = it.Y - scrollY;
            double prog = (pos - it.GapS) / (it.GapE - it.GapS);
            float s = 1f + 0.08f * it.Act;
            canvas.SaveState();
            canvas.Translate(0, y + it.H / 2);
            canvas.Scale(s, s);
            canvas.Translate(0, -it.H / 2);
            for (int d = 0; d < 3; d++)
            {
                float a = (float)Math.Clamp(prog * 3 - d, 0, 1);
                canvas.FillColor = Lerp(Dim, Accent, a).WithAlpha(0.45f + 0.55f * a);
                float r = 5f + (a > 0 && a < 1 ? 1.5f : 0);
                canvas.FillCircle(12 + d * 22, it.GapY + GapH / 2, r);
            }
            canvas.RestoreState();
            anyAnim = true;
        }
        if (anyAnim) settled = false;
    }
}
