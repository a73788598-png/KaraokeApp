using CoreGraphics;
using KaraokeApp.Controls;
using KaraokeApp.Services;
using UIKit;

namespace KaraokeApp;

/// <summary>iPhone ниже iOS 26: своя матовая панель вкладок поверх экрана; системная панель прячется. Долгое нажатие — своё меню (TabMenu).</summary>
static class GlobalTabBar
{
    static UIView wrap;
    static MatteTabBar bar;
    static TabMenu activeMenu;
    const double Gap = 16, Bottom = 18;

    public static bool Needed => !UIDevice.CurrentDevice.CheckSystemVersion(26, 0);

    public static void Install()
    {
        try
        {
            if (!Needed || wrap != null) return;
            var tc = IosTabs.FindTabController();
            var ctx = Application.Current?.Windows.FirstOrDefault()?.Handler?.MauiContext;
            if (tc == null || ctx == null) return;
            bar = new MatteTabBar();
            var native = Microsoft.Maui.Platform.ElementExtensions.ToPlatform(bar, ctx);
            var host = tc.View;
            double h = MatteTabBar.BarHeight;
            wrap = new UIView(new CGRect(Gap, host.Bounds.Height - Bottom - h, host.Bounds.Width - Gap * 2, h))
            {
                AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleTopMargin,
                BackgroundColor = UIColor.Clear
            };
            wrap.Layer.ShadowColor = UIColor.Black.CGColor; wrap.Layer.ShadowOpacity = 0.35f; wrap.Layer.ShadowRadius = 14; wrap.Layer.ShadowOffset = new CGSize(0, 6);
            native.Frame = wrap.Bounds;
            native.AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight;
            wrap.AddSubview(native);
            host.AddSubview(wrap);

            var lp = new UILongPressGestureRecognizer(r =>
            {
                try
                {
                    var win = wrap.Window; if (win == null) return;
                    if (r.State == UIGestureRecognizerState.Began)
                    {
                        var pt = r.LocationInView(wrap);
                        int idx = (int)Math.Clamp(pt.X / Math.Max(1.0, (double)wrap.Bounds.Width) * 4, 0, 3);
                        UIView anchor = bar.Cell(idx).Handler?.PlatformView as UIView;
                        UIKit.UIImpactFeedbackGenerator.GetFeedbackGenerator(UIKit.UIImpactFeedbackStyle.Medium).ImpactOccurred();
                        activeMenu = TabMenu.Show(win, anchor, IosTabs.MenuItems(idx));
                    }
                    else if (r.State == UIGestureRecognizerState.Changed) activeMenu?.Move(win, r.LocationInView(win));
                    else if (r.State == UIGestureRecognizerState.Ended) { activeMenu?.Move(win, r.LocationInView(win)); activeMenu?.Release(); }
                    else if (r.State == UIGestureRecognizerState.Cancelled || r.State == UIGestureRecognizerState.Failed) activeMenu?.Cancel();
                }
                catch { }
            }) { MinimumPressDuration = 0.35, AllowableMovement = 10000, CancelsTouchesInView = true };
            wrap.AddGestureRecognizer(lp);

            if (Shell.Current != null)
                Shell.Current.Navigated += (_, _) => { Update(); Foundation.NSTimer.CreateScheduledTimer(0.3, __ => Update()); };
            Update();
            Dbg.Log("панель", "своя матовая панель установлена (iOS < 26)");
        }
        catch (Exception ex) { Dbg.Log("панель", "ошибка установки: " + ex.Message); }
    }

    public static void Update()
    {
        try
        {
            if (wrap == null) return;
            // системную панель прячем (место под неё остаётся — отступы страниц те же)
            var tc = IosTabs.FindTabController();
            if (tc != null) { tc.TabBar.Alpha = 0; tc.TabBar.UserInteractionEnabled = false; }
            var page = Shell.Current?.CurrentPage;
            bool show = MatteTabBar.ShouldShow(page);
            bar.Refresh();
            if (show)
            {
                wrap.Hidden = false;
                wrap.Superview?.BringSubviewToFront(wrap);
                UIView.Animate(0.15, () => wrap.Alpha = 1, () => { });
            }
            else { wrap.Alpha = 0; wrap.Hidden = true; }
        }
        catch { }
    }
}
