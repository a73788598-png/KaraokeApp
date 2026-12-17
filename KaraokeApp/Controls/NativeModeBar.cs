namespace KaraokeApp.Controls;

/// <summary>
/// Переключатель «Оригинал / Караоке / Только голос».
/// iPhone: СИСТЕМНЫЙ UISegmentedControl — на iOS 26 это родное жидкое стекло с «таблеткой», которую можно тянуть пальцем (как нижняя панель).
/// Другие платформы: контрол не показывается (там остаётся прежний переключатель на странице).
/// </summary>
public sealed class NativeModeBar : ContentView
{
    public event Action<int> Selected;
    int index = -1;
#if IOS
    UIKit.UISegmentedControl seg;
#endif

    public NativeModeBar()
    {
        HeightRequest = 46;
#if IOS
        HandlerChanged += (_, _) => Attach();
#else
        IsVisible = false;
#endif
    }

    public static bool Supported =>
#if IOS
        true;
#else
        false;
#endif

    /// <summary>-1 = ни один (свой микс).</summary>
    public int SelectedIndex
    {
        get => index;
        set
        {
            index = value;
#if IOS
            if (seg != null) seg.SelectedSegment = value;
#endif
        }
    }

#if IOS
    void Attach()
    {
        if (seg != null || Handler?.PlatformView is not UIKit.UIView host) return;
        seg = new UIKit.UISegmentedControl(new[] { "Оригинал", "Караоке", "Только голос" })
        {
            AutoresizingMask = UIKit.UIViewAutoresizing.FlexibleWidth | UIKit.UIViewAutoresizing.FlexibleHeight,
            Frame = host.Bounds,
            SelectedSegment = index,
            OverrideUserInterfaceStyle = UIKit.UIUserInterfaceStyle.Dark,
        };
        seg.ValueChanged += (_, _) =>
        {
            try { new UIKit.UISelectionFeedbackGenerator().SelectionChanged(); } catch { }
            index = (int)seg.SelectedSegment;
            Selected?.Invoke(index);
        };
        host.AddSubview(seg);
    }
#endif
}
