using Microsoft.Maui.Graphics;

namespace KaraokeApp.Controls;

/// <summary>
/// «Лицо» Карателя: переливающийся шар с двумя белыми глазками. Глазки моргают, следят за взглядом (Look), меняют мимику (Mood:
/// idle / listen / surprised / think / sleepy / happy), шар медленно «дышит». Рисуется сам (без картинок), по макету помощника.
/// </summary>
public sealed class KaraEyesView : GraphicsView, IDrawable
{
    public static readonly string[] Themes = { "astra", "akita", "zefir" };
    static readonly Dictionary<string, (Color b, Color c1, Color c2)> Pal = new()
    {
        ["astra"] = (Color.FromArgb("#6A58D8"), Color.FromArgb("#FF4FA3"), Color.FromArgb("#56CCFF")),
        ["akita"] = (Color.FromArgb("#D9733A"), Color.FromArgb("#FFD36E"), Color.FromArgb("#FF4F7A")),
        ["zefir"] = (Color.FromArgb("#C9619F"), Color.FromArgb("#FFE3F1"), Color.FromArgb("#9A7BFF")),
    };

    /// <summary>Герой лица: по умолчанию тот, что выбран в Настройки → Стикерсы (Астра / Акита / Зефир).</summary>
    public string Theme { get; set; } = KaraokeApp.Services.Stickers.PetId;
    public string Mood { get; set; } = "idle";
    public bool Plate { get; set; } = true;
    /// <summary>Большой шар голосового режима: третье световое пятно, дыхание по громкости.</summary>
    public bool Orb { get; set; }
    public double EyeScale { get; set; } = 1;
    /// <summary>Громкость 0..1 (голосовой режим): шар слегка увеличивается.</summary>
    public double Level { get; set; }

    double tx, ty, gx, gy, sx = 1, sy = 1, sy2 = 1, ox, oy, happy, t;
    DateTime last;
    IDispatcherTimer timer;
    /// <summary>Пока значок скрыт или чат закрыт — не рисуем (экономит главный поток).</summary>
    public bool Paused { get; set; }

    public KaraEyesView()
    {
        Drawable = this;
        InputTransparent = true;
        HandlerChanged += (_, _) => { if (Handler != null) Start(); else Stop(); };
        KaraokeApp.Services.Stickers.Changed += OnPet;
        Unloaded += (_, _) => KaraokeApp.Services.Stickers.Changed -= OnPet;
        Loaded += (_, _) => { KaraokeApp.Services.Stickers.Changed -= OnPet; KaraokeApp.Services.Stickers.Changed += OnPet; Theme = KaraokeApp.Services.Stickers.PetId; };
    }

    /// <summary>Куда смотрят глазки: смещение в «клетках» макета, −8…8 по каждой оси.</summary>
    void OnPet() { Theme = KaraokeApp.Services.Stickers.PetId; Invalidate(); }

    public void Look(double dx, double dy) { tx = Math.Clamp(dx, -8, 8); ty = Math.Clamp(dy, -8, 8); }

    static (double sx, double sy, double sy2, double ox, double oy, double happy) M(string m) => m switch
    {
        "listen" => (1.05, 1.12, 1.12, 0, 0, 0),
        "surprised" => (1.12, 1.28, 1.28, 0, 0, 0),
        "think" => (1, 0.62, 0.8, 5, -6, 0),
        "sleepy" => (1.1, 0.16, 0.16, 0, 4, 0),
        "happy" => (1, 1, 1, 0, -1, 1),
        _ => (1, 1, 1, 0, 0, 0)
    };

    void Start()
    {
        if (timer != null) return;
        last = DateTime.UtcNow;
        try
        {
            timer = Dispatcher.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(Orb ? 33 : 50);
            timer.Tick += (_, _) => Step();
            timer.Start();
        }
        catch { timer = null; }
    }

    void Stop() { try { timer?.Stop(); } catch { } timer = null; }

    static double Ease(double cur, double target, double a) => cur + (target - cur) * a;

    void Step()
    {
        if (Paused) { last = DateTime.UtcNow; return; }
        var now = DateTime.UtcNow;
        double dt = Math.Min(0.1, (now - last).TotalSeconds);
        last = now; t += dt;
        double ag = 1 - Math.Exp(-dt * 6), am = 1 - Math.Exp(-dt * 9);
        gx = Ease(gx, tx, ag); gy = Ease(gy, ty, ag);
        var m = M(Mood);
        sx = Ease(sx, m.sx, am); sy = Ease(sy, m.sy, am); sy2 = Ease(sy2, m.sy2, am);
        ox = Ease(ox, m.ox, am); oy = Ease(oy, m.oy, am); happy = Ease(happy, m.happy, am);
        if (Orb) Scale = 1 + Level * 0.12;
        Invalidate();
    }

    static double BlinkK(double time)
    {
        double f = (time % 5.4) / 5.4, closed = 2.0 / 18;
        if (f < 0.93) return 1;
        if (f < 0.96) return 1 + (closed - 1) * ((f - 0.93) / 0.03);
        return closed + (1 - closed) * ((f - 0.96) / 0.04);
    }

    static void Blob(ICanvas c, float cx, float cy, float r, Color col, float alpha)
    {
        var paint = new RadialGradientPaint(new[] { new PaintGradientStop(0f, col.WithAlpha(alpha)), new PaintGradientStop(1f, col.WithAlpha(0f)) })
        { Center = new Point(0.5, 0.5), Radius = 0.5 };
        var rect = new RectF(cx - r, cy - r, r * 2, r * 2);
        c.SetFillPaint(paint, rect);
        c.FillRectangle(rect);
    }

    public void Draw(ICanvas canvas, RectF dirty)
    {
        float s = dirty.Width / 100f;
        canvas.SaveState();
        canvas.Translate(dirty.X, dirty.Y);
        canvas.Scale(s, s);
        var pal = Pal.TryGetValue(Theme ?? "astra", out var p) ? p : Pal["astra"];

        if (Plate)
        {
            canvas.SaveState();
            var clip = new PathF(); clip.AppendCircle(50, 50, 50);
            canvas.ClipPath(clip);
            canvas.FillColor = pal.b;
            canvas.FillRectangle(0, 0, 100, 100);
            double a1 = t * 2 * Math.PI / 9, a2 = -t * 2 * Math.PI / 13, a3 = t * 2 * Math.PI / 19;
            float k = Orb ? 1.15f : 1f;
            Blob(canvas, 50 + (float)(-14 * Math.Cos(a1) + 16 * Math.Sin(a1)), 50 + (float)(-14 * Math.Sin(a1) - 16 * Math.Cos(a1)), 36 * k, pal.c1, .9f);
            Blob(canvas, 50 + (float)(14 * Math.Cos(a2) - 16 * Math.Sin(a2)), 50 + (float)(14 * Math.Sin(a2) + 16 * Math.Cos(a2)), 34 * k, pal.c2, .85f);
            if (Orb) Blob(canvas, 50 + (float)(-6 * Math.Cos(a3) - 12 * Math.Sin(a3)), 50 + (float)(-6 * Math.Sin(a3) + 12 * Math.Cos(a3)), 36 * k, Color.FromArgb("#F6ECFF"), .6f);
            canvas.RestoreState();
        }

        // глазки
        canvas.SaveState();
        canvas.Translate(50, 50); canvas.Scale((float)EyeScale, (float)EyeScale); canvas.Translate(-50, -50);
        canvas.Translate((float)(gx + ox), (float)(gy + oy));
        canvas.SetShadow(new SizeF(0, 0), 2.5f, Colors.White.WithAlpha(.6f));
        double blink = BlinkK(t);
        foreach (var ex in new[] { 36f, 64f })
        {
            canvas.FillColor = Colors.White;
            canvas.Alpha = (float)(1 - happy);
            if (happy < 0.99)
            {
                double w = 11 * sx, h = 18 * (ex < 50 ? sy : sy2) * blink;
                canvas.FillRoundedRectangle((float)(ex - w / 2), (float)(50 - h / 2), (float)w, (float)h, (float)Math.Min(5.5, h / 2));
            }
            if (happy > 0.01)
            {
                canvas.Alpha = (float)happy;
                canvas.StrokeColor = Colors.White; canvas.StrokeSize = 4.4f; canvas.StrokeLineCap = LineCap.Round;
                var arc = new PathF(); arc.MoveTo(ex - 7, 53); arc.QuadTo(ex, 44, ex + 7, 53);
                canvas.DrawPath(arc);
            }
        }
        canvas.RestoreState();
        canvas.RestoreState();
    }
}
