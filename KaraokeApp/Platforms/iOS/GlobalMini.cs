using CoreGraphics;
using KaraokeApp.Controls;
using KaraokeApp.Services;
using UIKit;

namespace KaraokeApp;

/// <summary>
/// Один общий мини-плеер на iPhone: лежит поверх нижней панели, одинаковый на всех вкладках, обновляется всегда.
/// Виден только на страницах, где есть MiniPlayerSpace (то есть где нижняя панель на месте и нужен мини-плеер).
/// </summary>
static class GlobalMini
{
    static UIView wrap;
    static MiniPlayer mp;
    const double BoxH = 70, BottomGap = 105;   // от низа экрана до нижнего края плашки (как раньше: 97 + 8)

    public static void Install()
    {
        try
        {
            if (wrap != null) return;
            var tc = IosTabs.FindTabController();
            var ctx = Application.Current?.Windows.FirstOrDefault()?.Handler?.MauiContext;
            if (tc == null || ctx == null) return;
            mp = new MiniPlayer();
            mp.SetGlobal();
            var native = Microsoft.Maui.Platform.ElementExtensions.ToPlatform(mp, ctx);
            var host = tc.View;
            wrap = new UIView(new CGRect(20, host.Bounds.Height - BottomGap - BoxH, host.Bounds.Width - 40, BoxH))
            {
                AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleTopMargin,
                BackgroundColor = UIColor.Clear,
                Hidden = true,
                ClipsToBounds = false
            };
            native.Frame = wrap.Bounds;
            native.AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight;
            wrap.AddSubview(native);
            host.AddSubview(wrap);
            mp.Refresh();
            Playback.Changed += () => MainThread.BeginInvokeOnMainThread(Update);
            if (Shell.Current != null)
            {
                Shell.Current.Navigating += (_, e) => { if (e.Source == ShellNavigationSource.Push) Hide(); };
                Shell.Current.Navigated += (_, _) => { Update(); PageRevive.Run(); Foundation.NSTimer.CreateScheduledTimer(0.35, __ => { Update(); PageRevive.Run(); }); Foundation.NSTimer.CreateScheduledTimer(1.2, __ => PageRevive.Run()); };
            }
            Update();
        }
        catch { }
    }

    static void Hide()
    {
        try { if (wrap != null && !wrap.Hidden) UIView.Animate(0.12, () => wrap.Alpha = 0, () => { }); }
        catch { }
    }

    public static bool Shown => wrap != null && !wrap.Hidden && wrap.Alpha > 0.01;

    public static void Update()
    {
        bool was = Shown;
        try { UpdateCore(); } catch { }
        if (was != Shown) TopFade.ReapplyAll();
    }

    static void UpdateCore()
    {
        try
        {
            if (wrap == null) return;
            var page = Shell.Current?.CurrentPage;
            bool show = Playback.Track != null && MiniPlayerSpace.PageHas(page);
            if (show)
            {
                mp.Refresh();
                wrap.Hidden = false;
                wrap.Superview?.BringSubviewToFront(wrap);
                UIView.Animate(0.15, () => wrap.Alpha = 1, () => { });
            }
            else { wrap.Alpha = 0; wrap.Hidden = true; }
        }
        catch { }
    }
}
