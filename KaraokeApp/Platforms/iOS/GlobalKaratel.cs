using CoreGraphics;
using KaraokeApp.Controls;
using KaraokeApp.Pages;
using KaraokeApp.Services;
using UIKit;

namespace KaraokeApp;

/// <summary>
/// Плавающий круглый значок «Каратель»: лежит поверх нижней панели на главных вкладках, перетаскивается пальцем, тап открывает чат.
/// Касания обрабатывает сама подложка (нативные жесты), сам значок — только картинка.
/// </summary>
static class GlobalKaratel
{
    static UIView wrap;
    const double Size = 54;
    static CGPoint? saved;

    public static void Install()
    {
        try
        {
            if (wrap != null) return;
            var tc = IosTabs.FindTabController();
            var ctx = Application.Current?.Windows.FirstOrDefault()?.Handler?.MauiContext;
            if (tc == null || ctx == null) return;
            var face = new Border
            {
                WidthRequest = Size, HeightRequest = Size, StrokeThickness = 2, Stroke = Color.FromArgb("#FF3EA5"),
                BackgroundColor = Color.FromArgb("#14101F"), InputTransparent = true,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(Size / 2) },
                Content = new Image { Source = "karanova_logo.png", Aspect = Aspect.AspectFill, InputTransparent = true }
            };
            var native = Microsoft.Maui.Platform.ElementExtensions.ToPlatform(face, ctx);
            var host = tc.View;
            wrap = new UIView(new CGRect(host.Bounds.Width - Size - 14, host.Bounds.Height - 105 - 70 - Size - 12, Size, Size))
            {
                AutoresizingMask = UIViewAutoresizing.FlexibleLeftMargin | UIViewAutoresizing.FlexibleTopMargin,
                BackgroundColor = UIColor.Clear,
                Hidden = true
            };
            wrap.Layer.ShadowColor = UIColor.FromRGB(255, 46, 147).CGColor;
            wrap.Layer.ShadowOpacity = 0.45f;
            wrap.Layer.ShadowRadius = 10;
            wrap.Layer.ShadowOffset = new CGSize(0, 4);
            native.Frame = wrap.Bounds;
            native.UserInteractionEnabled = false;
            wrap.AddSubview(native);

            var tap = new UITapGestureRecognizer(() => { _ = KaratelPage.ShowAsync(); });
            var pan = new UIPanGestureRecognizer(() => { });
            pan.AddTarget(() =>
            {
                var sv = wrap.Superview; if (sv == null) return;
                var t = pan.TranslationInView(sv);
                pan.SetTranslation(CGPoint.Empty, sv);
                double cx = (double)wrap.Center.X + (double)t.X, cy = (double)wrap.Center.Y + (double)t.Y;
                double bw = (double)sv.Bounds.Width, bh = (double)sv.Bounds.Height, h = Size / 2;
                cx = Math.Clamp(cx, h + 6, bw - h - 6);
                cy = Math.Clamp(cy, 90, bh - 100);
                wrap.Center = new CGPoint(cx, cy);
                if (pan.State == UIGestureRecognizerState.Ended)
                {
                    // прилипает к ближайшему краю
                    double x = cx < bw / 2 ? h + 12 : bw - h - 12;
                    UIView.Animate(0.2, () => wrap.Center = new CGPoint(x, cy));
                    saved = new CGPoint(x, cy);
                }
            });
            wrap.AddGestureRecognizer(tap);
            wrap.AddGestureRecognizer(pan);
            host.AddSubview(wrap);
            if (Shell.Current != null)
            {
                Shell.Current.Navigating += (_, e) => { if (e.Source == ShellNavigationSource.Push) Hide(); };
                Shell.Current.Navigated += (_, _) => { Update(); Foundation.NSTimer.CreateScheduledTimer(0.35, __ => Update()); };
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

    public static void Update()
    {
        try
        {
            if (wrap == null) return;
            var page = Shell.Current?.CurrentPage;
            // там же, где общий мини-плеер: главные вкладки с нижней панелью
            bool show = page is Pages.HomePage || page is Pages.ChartsPage || page is Pages.SearchPage || page is Pages.LibraryPage;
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
