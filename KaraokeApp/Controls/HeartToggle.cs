using KaraokeApp.Services;

namespace KaraokeApp.Controls;

/// <summary>Сердечко «в избранное»: белый контур, после нажатия — красное. BindingContext — трек (TrackItem) или запись чарта (ChartEntry).</summary>
public class HeartToggle : ImageButton
{
    public bool Plain { get; set; }          // без тёмной подложки (в строках списков)
    public double Box { get; set; } = 34;

    public HeartToggle()
    {
        Aspect = Aspect.AspectFit;
        BackgroundColor = Colors.Transparent;
        Clicked += OnClick;
        BindingContextChanged += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            Hearts.Changed += Refresh; Refresh();
#if ANDROID
            try { if (Handler?.PlatformView is Android.Views.View av) KaraokeApp.PressFx.Register(av, 1.18f); } catch { }
#endif
        };
        Unloaded += (_, _) => Hearts.Changed -= Refresh;
    }

    void Refresh()
    {
        try
        {
            if (!MainThread.IsMainThread) { MainThread.BeginInvokeOnMainThread(Refresh); return; }
            WidthRequest = HeightRequest = Box;
            Padding = Box * 0.22;
            CornerRadius = (int)(Box / 2);
            BackgroundColor = Plain ? Colors.Transparent : Color.FromArgb("#66000000");
            Source = Hearts.Is(BindingContext) ? "i_heart_red.png" : "i_heart_line.png";
        }
        catch { }
    }

    void OnClick(object sender, EventArgs e)
    {
        if (BindingContext == null) return;
        Haptic.Tap();
        Hearts.Toggle(BindingContext);
    }
}
