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
    static bool hooked;
    static TabMenuAndroid menu;

    public static void Install()
    {
        try
        {
            if (wrap != null) { Update(); return; }
            var act = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
            var ctx = Application.Current?.Windows.FirstOrDefault()?.Handler?.MauiContext;
            if (act == null || ctx == null) return;
            var root = act.FindViewById<ViewGroup>(Android.Resource.Id.Content);
            if (root == null) return;
            bar = new MatteTabBar();
            var native = Microsoft.Maui.Platform.ElementExtensions.ToPlatform(bar, ctx);
            float d = act.Resources.DisplayMetrics.Density;
            wrap = new FrameLayout(act);
            wrap.AddView(native, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(MatteTabBar.BarHeight * d)));
            root.AddView(wrap, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(MatteTabBar.BarHeight * d))
            { Gravity = GravityFlags.Bottom, LeftMargin = (int)(16 * d), RightMargin = (int)(16 * d), BottomMargin = (int)(14 * d) });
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
                            v.PerformHapticFeedback(FeedbackConstants.LongPress);
                            e.Handled = true;
                        }
                        catch { }
                    };
                    v.Touch += (_, e) =>
                    {
                        var a = e.Event.Action;
                        if (menu != null && a == MotionEventActions.Move) menu.Move(e.Event.RawX, e.Event.RawY);
                        else if (a == MotionEventActions.Up || a == MotionEventActions.Cancel) { var m = menu; menu = null; if (a == MotionEventActions.Up) m?.Release(); }
                        e.Handled = false;
                    };
                }
            }
            if (!hooked && Shell.Current != null)
            {
                hooked = true;
                Shell.Current.Navigated += (_, _) => MainThread.BeginInvokeOnMainThread(Update);
            }
            Update();
            Dbg.Log("панель", "своя матовая панель установлена (Android)");
        }
        catch (Exception ex) { Dbg.Log("панель", "ошибка установки: " + ex.Message); }
    }

    public static bool Shown => wrap != null && wrap.Visibility == ViewStates.Visible;
    public static void Raise() { try { if (Shown) wrap.BringToFront(); } catch { } }

    public static void Update()
    {
        try
        {
            if (wrap == null) return;
            bar.Refresh();
            wrap.Visibility = MatteTabBar.ShouldShow(Shell.Current?.CurrentPage) ? ViewStates.Visible : ViewStates.Gone;
            if (wrap.Visibility == ViewStates.Visible) wrap.BringToFront();
            GlobalMini.Update();
        }
        catch { }
    }
}
