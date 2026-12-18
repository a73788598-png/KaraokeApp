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
/// <summary>Невидимый «наблюдатель» за касаниями: никогда не срабатывает как жест, поэтому ничему не мешает, но сообщает, куда нажал палец (глазки Карателя смотрят туда).</summary>
sealed class TouchSpy : UIGestureRecognizer
{
    public Action<CGPoint> OnPoint;
    public TouchSpy() { CancelsTouchesInView = false; DelaysTouchesBegan = false; DelaysTouchesEnded = false; }
    void Report(Foundation.NSSet touches)
    {
        try { var t = touches.AnyObject as UITouch; if (t != null && View != null) OnPoint?.Invoke(t.LocationInView(View)); } catch { }
    }
    public override void TouchesBegan(Foundation.NSSet touches, UIEvent evt) { Report(touches); }
    public override void TouchesMoved(Foundation.NSSet touches, UIEvent evt) { Report(touches); }
    public override void TouchesEnded(Foundation.NSSet touches, UIEvent evt) { Report(touches); State = UIGestureRecognizerState.Failed; }
    public override void TouchesCancelled(Foundation.NSSet touches, UIEvent evt) { State = UIGestureRecognizerState.Failed; }
}

static class GlobalKaratel
{
    static UIView wrap; static bool spyHooked;
    const double Size = 54;
    static CGPoint? saved;
    static KaraEyesView eyes;
    static DateTime lastTouch = DateTime.UtcNow;
    static Foundation.NSTimer idleTimer;
    static readonly Random rnd = new();

    /// <summary>Глазки смотрят на точку экрана (finger) — вызывается при касании/перетаскивании.</summary>
    public static void LookAt(CGPoint pt)
    {
        try
        {
            if (eyes == null || wrap == null) return;
            lastTouch = DateTime.UtcNow;
            double dx = (double)pt.X - (double)wrap.Center.X, dy = (double)pt.Y - (double)wrap.Center.Y;
            double d = Math.Sqrt(dx * dx + dy * dy); if (d < 1) { eyes.Look(0, 0); return; }
            double k = Math.Min(1, d / 80) * 8 / d;
            eyes.Look(dx * k, dy * k);
            if (eyes.Mood == "sleepy") eyes.Mood = "idle";
        }
        catch { }
    }

    static void StartIdle()
    {
        idleTimer ??= Foundation.NSTimer.CreateRepeatingScheduledTimer(1.9, _ =>
        {
            try
            {
                if (eyes == null || wrap == null || wrap.Hidden) return;
                double idle = (DateTime.UtcNow - lastTouch).TotalSeconds;
                if (idle > 15) { eyes.Mood = "sleepy"; eyes.Look(0, 3); return; }
                if (idle > 2.6)
                {
                    // осматривается: аватарка, нижняя панель, центр
                    var sv = wrap.Superview; if (sv == null) return;
                    var targets = new[] { new CGPoint(sv.Bounds.Width - 40, 70), new CGPoint(sv.Bounds.Width / 2, sv.Bounds.Height - 40), new CGPoint(sv.Bounds.Width / 2, sv.Bounds.Height / 2), new CGPoint(40, 70) };
                    var tp = targets[rnd.Next(targets.Length)];
                    double dx = (double)tp.X - (double)wrap.Center.X, dy = (double)tp.Y - (double)wrap.Center.Y;
                    double d = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
                    eyes.Look(dx / d * 6, dy / d * 6);
                    if (eyes.Mood == "happy" || eyes.Mood == "surprised") eyes.Mood = "idle";
                }
            }
            catch { }
        });
    }

    public static void Install()
    {
        try
        {
            if (wrap != null) return;
            var tc = IosTabs.FindTabController();
            var ctx = Application.Current?.Windows.FirstOrDefault()?.Handler?.MauiContext;
            if (tc == null || ctx == null) return;
            eyes = new KaraEyesView { WidthRequest = Size, HeightRequest = Size, InputTransparent = true };
            var face = eyes;
            var native = Microsoft.Maui.Platform.ElementExtensions.ToPlatform(face, ctx);
            var host = tc.View;
            wrap = new UIView(new CGRect(host.Bounds.Width - Size - 14, host.Bounds.Height - 105 - 70 - Size - 12, Size, Size))
            {
                AutoresizingMask = UIViewAutoresizing.FlexibleLeftMargin | UIViewAutoresizing.FlexibleTopMargin,
                BackgroundColor = UIColor.Clear,
                Hidden = true
            };
            wrap.Layer.CornerRadius = (nfloat)(Size / 2); wrap.Layer.ShadowColor = UIColor.FromRGB(255, 46, 147).CGColor;
            wrap.Layer.ShadowOpacity = 0.45f;
            wrap.Layer.ShadowRadius = 10;
            wrap.Layer.ShadowOffset = new CGSize(0, 4);
            native.Frame = wrap.Bounds;
            native.UserInteractionEnabled = false;
            wrap.AddSubview(native);

            var tap = new UITapGestureRecognizer(() =>
            {
                lastTouch = DateTime.UtcNow;
                if (eyes != null) { eyes.Mood = "happy"; eyes.Look(0, 0); }
                Task.Delay(450).ContinueWith(_ => MainThread.BeginInvokeOnMainThread(() => { _ = KaratelPage.ShowAsync(); }));
                Task.Delay(1400).ContinueWith(_ => MainThread.BeginInvokeOnMainThread(() => { if (eyes != null) eyes.Mood = "idle"; }));
            });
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
                lastTouch = DateTime.UtcNow;
                if (eyes != null && pan.State == UIGestureRecognizerState.Began) eyes.Mood = "surprised";
                if (eyes != null) eyes.Look(Math.Clamp((double)t.X, -8, 8), Math.Clamp((double)t.Y, -8, 8));
                if (pan.State == UIGestureRecognizerState.Cancelled || pan.State == UIGestureRecognizerState.Failed) { if (eyes != null) eyes.Mood = "idle"; }
                if (pan.State == UIGestureRecognizerState.Ended)
                {
                    // прилипает к ближайшему краю
                    double x = cx < bw / 2 ? h + 12 : bw - h - 12;
                    UIView.Animate(0.2, () => wrap.Center = new CGPoint(x, cy));
                    saved = new CGPoint(x, cy);
                    if (eyes != null) { eyes.Mood = "idle"; eyes.Look(0, 0); }
                }
            });
            wrap.AddGestureRecognizer(tap);
            wrap.AddGestureRecognizer(pan);
            host.AddSubview(wrap);
            // глазки смотрят туда, куда нажимает/ведёт палец по любому месту экрана (нижняя панель, списки…)
            if (!spyHooked)
            {
                spyHooked = true;
                TouchHub.Touch += (winPt, phase) =>
                {
                    try
                    {
                        if (wrap == null || wrap.Hidden || wrap.Superview == null || wrap.Window == null) return;
                        var p = wrap.Superview.ConvertPointFromView(winPt, wrap.Window);
                        LookAt(p);
                    }
                    catch { }
                };
                Dbg.Log("каратель", "глазки: перехват касаний включён");
            }
            StartIdle();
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
