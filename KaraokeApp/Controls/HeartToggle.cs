using KaraokeApp.Services;

namespace KaraokeApp.Controls;

/// <summary>Сердечко «в избранное»: белый контур, после нажатия — красное. BindingContext — трек (TrackItem) или запись чарта (ChartEntry).</summary>
public class HeartToggle : ImageButton
{
    public bool Plain { get; set; }          // без тёмной подложки (в строках списков)
    public double Box { get; set; } = 34;
    public bool GlassOn { get; set; }        // iOS 26: стеклянная кнопка, значок меняется через конфигурацию
    public string CurrentIcon => Hearts.Is(BindingContext) ? "i_heart_red.png" : "i_heart_line.png";

    public HeartToggle()
    {
        Aspect = Aspect.AspectFit;
        BackgroundColor = Colors.Transparent;
        Clicked += OnClick;
        BindingContextChanged += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            Hearts.Changed += Refresh; Refresh();
        };
        Unloaded += (_, _) => Hearts.Changed -= Refresh;
    }

    void Refresh()
    {
        try
        {
            if (!MainThread.IsMainThread) { MainThread.BeginInvokeOnMainThread(Refresh); return; }
            WidthRequest = HeightRequest = Box;
#if IOS
            if (!Plain)
            {
                // на iPhone сердечки на обложках — стекло (см. MauiProgram); подложку не рисуем
                if (GlassOn) { if (Handler?.PlatformView is UIKit.UIButton ub) NativeGlass.SetGlassIcon(ub, CurrentIcon, Box * 0.5); }
                else Source = CurrentIcon;
                return;
            }
#endif
            Padding = Box * 0.22;
            CornerRadius = (int)(Box / 2);
            BackgroundColor = Plain ? Colors.Transparent : Color.FromArgb("#66000000");
            Source = CurrentIcon;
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
