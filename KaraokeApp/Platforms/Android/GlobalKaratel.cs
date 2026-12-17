using Android.Views;
using View = Android.Views.View;
using Android.Widget;
using KaraokeApp.Controls;
using KaraokeApp.Pages;
using KaraokeApp.Services;

namespace KaraokeApp;

/// <summary>Плавающий значок Каратель на Android (глазки). Лежит поверх экрана на Главной / Чартах / Поиске / Медиатеке, перетаскивается, тап открывает чат.</summary>
static class GlobalKaratel
{
    const int SizeDp = 54;
    static FrameLayout wrap;
    static KaraEyesView eyes;
    static Shell hookedShell;
    static float downX, downY, startTx, startTy;
    static bool moved;

    public static void Install()
    {
        try
        {
            var act = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
            var ctx = Application.Current?.Windows.FirstOrDefault()?.Handler?.MauiContext;
            if (act == null || ctx == null) return;
            var root = act.FindViewById<ViewGroup>(Android.Resource.Id.Content);
            if (root == null) return;
            if (wrap != null && wrap.Parent == root) { Update(); return; }
            wrap = null; eyes = null;   // активность пересоздалась — строим заново
            eyes = new KaraEyesView { WidthRequest = SizeDp, HeightRequest = SizeDp, InputTransparent = true };
            var native = Microsoft.Maui.Platform.ElementExtensions.ToPlatform(eyes, ctx);
            float d = act.Resources.DisplayMetrics.Density;
            int px = (int)(SizeDp * d);
            wrap = new FrameLayout(act) { Visibility = ViewStates.Gone };
            wrap.AddView(native, new FrameLayout.LayoutParams(px, px));
            root.AddView(wrap, new FrameLayout.LayoutParams(px, px) { Gravity = GravityFlags.Bottom | GravityFlags.End, BottomMargin = (int)(150 * d), RightMargin = (int)(12 * d) });
            wrap.Touch += OnTouch;
            if (Shell.Current != null && hookedShell != Shell.Current)
            {
                hookedShell = Shell.Current;
                Shell.Current.Navigated += (_, _) => MainThread.BeginInvokeOnMainThread(Update);
            }
            Update();
            Dbg.Log("каратель", "значок Android установлен");
        }
        catch (Exception ex) { Dbg.Log("каратель", "значок Android: " + ex.Message); }
    }

    /// <summary>Глазки следят за пальцем на ЛЮБОМ месте экрана (вызывается из MainActivity.DispatchTouchEvent, касания не трогает).</summary>
    public static void Spy(MotionEvent ev)
    {
        try
        {
            if (wrap == null || eyes == null || wrap.Visibility != ViewStates.Visible || ev == null) return;
            var a = ev.Action;
            if (a == MotionEventActions.Up || a == MotionEventActions.Cancel) { if (eyes.Mood != "happy") { eyes.Mood = "idle"; eyes.Look(0, 0); } return; }
            if (a != MotionEventActions.Down && a != MotionEventActions.Move) return;
            var loc = new int[2]; wrap.GetLocationOnScreen(loc);
            float cx = loc[0] + wrap.Width / 2f, cy = loc[1] + wrap.Height / 2f;
            double dx = ev.RawX - cx, dy = ev.RawY - cy;
            double d = Math.Sqrt(dx * dx + dy * dy); if (d < 1) { eyes.Look(0, 0); return; }
            double k = Math.Min(1, d / (80 * wrap.Resources.DisplayMetrics.Density)) * 8 / d;
            eyes.Look(dx * k, dy * k);
            if (a == MotionEventActions.Down && eyes.Mood != "surprised") eyes.Mood = "listen";
        }
        catch { }
    }

    static void OnTouch(object sender, View.TouchEventArgs e)
    {
        var ev = e.Event;
        if (ev == null) return;
        switch (ev.Action)
        {
            case MotionEventActions.Down:
                downX = ev.RawX; downY = ev.RawY; startTx = wrap.TranslationX; startTy = wrap.TranslationY; moved = false;
                if (eyes != null) eyes.Mood = "surprised";
                break;
            case MotionEventActions.Move:
                {
                    float dx = ev.RawX - downX, dy = ev.RawY - downY;
                    if (Math.Abs(dx) + Math.Abs(dy) > 12) moved = true;
                    if (moved) { wrap.TranslationX = startTx + dx; wrap.TranslationY = startTy + dy; }
                    eyes?.Look(Math.Clamp(dx / 6, -8, 8), Math.Clamp(dy / 6, -8, 8));
                    break;
                }
            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                if (eyes != null) { eyes.Mood = "idle"; eyes.Look(0, 0); }
                if (!moved && ev.Action == MotionEventActions.Up)
                {
                    if (eyes != null) eyes.Mood = "happy";
                    MainThread.BeginInvokeOnMainThread(async () => { await Task.Delay(350); await KaratelPage.ShowAsync(); if (eyes != null) eyes.Mood = "idle"; });
                }
                else
                {
                    // прилипает к ближайшему краю экрана
                    var parent = wrap.Parent as View;
                    if (parent != null)
                    {
                        float center = wrap.Left + wrap.TranslationX + wrap.Width / 2f;
                        float target = center < parent.Width / 2f ? -(parent.Width - wrap.Width - (wrap.Parent as ViewGroup).PaddingRight * 0 - 2 * 12 * wrap.Resources.DisplayMetrics.Density) : 0;
                        wrap.Animate()?.TranslationX(target)?.SetDuration(200)?.Start();
                    }
                }
                break;
        }
        e.Handled = true;
    }

    public static void Update()
    {
        try
        {
            if (wrap == null) return;
            var page = Shell.Current?.CurrentPage;
            bool show = page is HomePage || page is ChartsPage || page is SearchPage || page is LibraryPage;
            wrap.Visibility = show ? ViewStates.Visible : ViewStates.Gone;
            if (eyes != null) eyes.Paused = !show;
            if (show) wrap.BringToFront();
        }
        catch { }
    }
}
