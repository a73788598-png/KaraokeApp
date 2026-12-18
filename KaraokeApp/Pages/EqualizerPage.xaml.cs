using KaraokeApp.Audio;
using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class EqualizerPage : ContentPage
{
    readonly EqDrawable drawable = new();
    bool loading = true;
    int dragBand = -1;
    float[] gains = new float[6];

    public EqualizerPage()
    {
        InitializeComponent();
        Graph.Drawable = drawable;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        loading = true;
        EqSwitch.IsToggled = EqSettings.On;
        gains = EqSettings.Gains;
        Redraw();
        BuildPresets();
        loading = false;
    }

    void Redraw()
    {
        drawable.Gains = gains;
        drawable.On = EqSettings.On;
        Graph.Invalidate();
    }

    void OnToggled(object sender, ToggledEventArgs e)
    {
        if (loading) return;
        Haptic.Tap();
        EqSettings.On = e.Value;
        Redraw();
    }

    void OnTouchStart(object sender, TouchEventArgs e)
    {
        var p = e.Touches.FirstOrDefault();
        dragBand = drawable.BandAt(p.X);
        Apply(p.Y);
    }

    void OnTouchDrag(object sender, TouchEventArgs e)
    {
        if (dragBand < 0) return;
        Apply(e.Touches.First().Y);
    }

    void OnTouchEnd(object sender, TouchEventArgs e)
    {
        if (dragBand >= 0) { EqSettings.Gains = gains; BuildPresets(); }
        dragBand = -1;
    }

    void Apply(float y)
    {
        if (dragBand < 0) return;
        float g = drawable.GainAt(y);
        if (Math.Abs(g - gains[dragBand]) < 0.05f) return;
        gains[dragBand] = g;
        EqSettings.Gains = gains;   // звук меняется сразу, пока двигаешь точку
        if (!EqSettings.On) { loading = true; EqSwitch.IsToggled = true; EqSettings.On = true; loading = false; }
        Redraw();
    }

    void BuildPresets()
    {
        PresetList.Children.Clear();
        var cur = EqSettings.PresetName;
        foreach (var (name, g) in EqSettings.Presets)
        {
            var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(28) }, Padding = new Thickness(0, 14), BackgroundColor = Colors.Transparent };
            row.Add(new Label { Text = name, FontSize = 16 }, 0, 0);
            if (name == cur) row.Add(new Label { Text = "✓", FontSize = 20, TextColor = Color.FromArgb("#FF3EA5") }, 1, 0);
            var gg = g;
            row.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(() =>
                {
                    Haptic.Tap();
                    gains = (float[])gg.Clone();
                    EqSettings.Gains = gains;
                    if (!EqSettings.On) { loading = true; EqSwitch.IsToggled = true; EqSettings.On = true; loading = false; }
                    Redraw();
                    BuildPresets();
                })
            });
            PresetList.Children.Add(row);
        }
    }

    async void OnBack(object sender, EventArgs e) { try { await Shell.Current.GoToAsync(".."); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }
}

/// <summary>График эквалайзера: 6 точек, тянутся вверх-вниз.</summary>
public sealed class EqDrawable : IDrawable
{
    public float[] Gains = new float[6];
    public bool On;
    float w, h;
    const float Pad = 28, Top = 20, Bottom = 40;

    float X(int i) => Pad + (w - 2 * Pad) * i / 5f;
    float Y(float g) => Top + (h - Top - Bottom) * (1 - (g + EqSettings.MaxDb) / (2 * EqSettings.MaxDb));

    public int BandAt(float x)
    {
        int best = 0; float d = float.MaxValue;
        for (int i = 0; i < 6; i++) { float dd = Math.Abs(X(i) - x); if (dd < d) { d = dd; best = i; } }
        return best;
    }

    public float GainAt(float y)
    {
        float f = 1 - (y - Top) / (h - Top - Bottom);
        return Math.Clamp((f * 2 - 1) * EqSettings.MaxDb, -EqSettings.MaxDb, EqSettings.MaxDb);
    }

    public void Draw(ICanvas canvas, RectF r)
    {
        w = r.Width; h = r.Height;
        var line = On ? Color.FromArgb("#FF3EA5") : Color.FromArgb("#5A5A6E");
        // сетка
        canvas.StrokeColor = Color.FromArgb("#23232F");
        canvas.StrokeSize = 1;
        for (int i = 0; i < 6; i++) canvas.DrawLine(X(i), Top, X(i), h - Bottom);
        canvas.DrawLine(Pad, Y(0), w - Pad, Y(0));

        // заливка под кривой
        var path = new PathF();
        path.MoveTo(X(0), h - Bottom);
        for (int i = 0; i < 6; i++) path.LineTo(X(i), Y(Gains[i]));
        path.LineTo(X(5), h - Bottom);
        path.Close();
        canvas.SetFillPaint(new LinearGradientPaint(
            new[] { new PaintGradientStop(0, line.WithAlpha(On ? 0.55f : 0.25f)), new PaintGradientStop(1, line.WithAlpha(0.03f)) },
            new Point(0, 0), new Point(0, 1)), new RectF(0, Top, w, h - Top - Bottom));
        canvas.FillPath(path);

        // линия и точки
        canvas.StrokeColor = line;
        canvas.StrokeSize = 4;
        canvas.StrokeLineJoin = LineJoin.Round;
        for (int i = 0; i < 5; i++) canvas.DrawLine(X(i), Y(Gains[i]), X(i + 1), Y(Gains[i + 1]));
        canvas.FillColor = Colors.White;
        for (int i = 0; i < 6; i++) canvas.FillCircle(X(i), Y(Gains[i]), 9);

        // подписи частот
        canvas.FontColor = Color.FromArgb("#9A9AB0");
        canvas.FontSize = 12;
        for (int i = 0; i < 6; i++)
            canvas.DrawString(EqSettings.FreqNames[i], X(i) - 36, h - Bottom + 8, 72, 24, HorizontalAlignment.Center, VerticalAlignment.Top);
    }
}
