using Android.Views;
using Android.Widget;
using KaraokeApp.Controls;
using KaraokeApp.Services;

namespace KaraokeApp;

/// <summary>Android: своя матовая панель вкладок поверх экрана (системная панель Shell скрыта в AppShell). Долгое нажатие — меню вкладки.</summary>
static class GlobalTabBar
{
    static FrameLayout wrap;
    static MatteTabBar bar;
    static Shell hookedShell;
    static TabMenuAndroid menu;

    public static void Install()
    {
        try
        {
            var act = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
            var ctx = Application.Current?.Windows.FirstOrDefault()?.Handler?.MauiContext;
            if (act == null || ctx == null) return;
            var root = act.FindViewById<ViewGroup>(Android.Resource.Id.Content);
            if (root == null) return;
            // активность могла пересоздаться (перезаход) — старая панель осталась в уничтоженном окне: строим заново
            if (wrap != null && wrap.Parent == root) { Update(); return; }
            wrap = null; menu = null;
            bar = new MatteTabBar();
            var native = Microsoft.Maui.Platform.ElementExtensions.ToPlatform(bar, ctx);
            float d = act.Resources.DisplayMetrics.Density;
            wrap = new FrameLayout(act);
            if (BackdropBlur.Supported) wrap.AddView(new BackdropBlur(act, () => root.GetChildAt(0), (float)(MatteTabBar.BarHeight / 2.0)), new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(MatteTabBar.BarHeight * d)));
            wrap.AddView(native, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(MatteTabBar.BarHeight * d)));
            root.AddView(wrap, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(MatteTabBar.BarHeight * d))
            { Gravity = GravityFlags.Bottom, LeftMargin = (int)(16 * d), RightMargin = (int)(16 * d), BottomMargin = (int)(14 * d) });
            ApplyInset(act);
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                if (bar.Cell(i).Handler?.PlatformView is Android.Views.View v)
                {
                    v.LongClickable = true;
                    v.LongClick += (_, e) =>
                    {
                        try
                        {
                            menu = TabMenuAndroid.Show(act, v, MatteTabBar.Items(idx));
                            if (menu != null) MatteTabBar.SuppressTapUntil = long.MaxValue;   // меню открыто — отпускание пальца не должно считаться нажатием на вкладку
                            v.PerformHapticFeedback(FeedbackConstants.LongPress);
                            e.Handled = true;
                        }
                        catch { }
                    };
                    v.Touch += (_, e) =>
                    {
                        var a = e.Event.Action;
                        if (menu != null && a == MotionEventActions.Move) menu.Move(e.Event.RawX, e.Event.RawY);
                        else if (a == MotionEventActions.Up || a == MotionEventActions.Cancel) { if (menu != null) MatteTabBar.SuppressTapUntil = Environment.TickCount64 + 700; var m = menu; menu = null; if (a == MotionEventActions.Up) m?.Release(); }
                        e.Handled = false;
                    };
                }
            }
            if (Shell.Current != null && hookedShell != Shell.Current)
            {
                hookedShell = Shell.Current;
                Shell.Current.Navigated += (_, _) => MainThread.BeginInvokeOnMainThread(Update);
            }
            Update();
            Dbg.Log("панель", "своя матовая панель установлена (Android)");
        }
        catch (Exception ex) { Dbg.Log("панель", "ошибка установки: " + ex.Message); }
    }

    /// <summary>Приподнимает панель над системной навигацией (на Android 15+ экран идёт под неё).</summary>
    public static int NavInset(Android.App.Activity act)
    {
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(30))
                return act.Window?.DecorView?.RootWindowInsets?.GetInsets(WindowInsets.Type.NavigationBars()).Bottom ?? 0;
        }
        catch { }
        return 0;
    }

    static void ApplyInset(Android.App.Activity act)
    {
        try
        {
            if (wrap?.LayoutParameters is FrameLayout.LayoutParams lp)
            {
                int bm = (int)(14 * act.Resources.DisplayMetrics.Density) + NavInset(act);
                if (lp.BottomMargin != bm) { lp.BottomMargin = bm; wrap.LayoutParameters = lp; }
            }
        }
        catch { }
    }

    public static int Inset { get; private set; }

    public static bool Shown => wrap != null && wrap.Visibility == ViewStates.Visible;
    public static void Raise() { try { if (Shown) wrap.BringToFront(); } catch { } }

    public static void Update()
    {
        try
        {
            if (wrap == null) return;
            bar.Refresh();
            ApplyInset(Microsoft.Maui.ApplicationModel.Platform.CurrentActivity);
            Inset = NavInset(Microsoft.Maui.ApplicationModel.Platform.CurrentActivity);
            Dbg.Log("панель", "Update: показ=" + MatteTabBar.ShouldShow(Shell.Current?.CurrentPage) + " страница=" + Shell.Current?.CurrentPage?.GetType().Name + " inset=" + Inset + " размер=" + wrap.Width + "x" + wrap.Height);
            wrap.Visibility = MatteTabBar.ShouldShow(Shell.Current?.CurrentPage) ? ViewStates.Visible : ViewStates.Gone;
            if (wrap.Visibility == ViewStates.Visible) wrap.BringToFront();
            GlobalMini.Update();
        }
        catch { }
    }
}
