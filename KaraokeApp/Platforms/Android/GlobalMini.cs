using Android.Views;
using Android.Widget;
using KaraokeApp.Controls;
using KaraokeApp.Services;

namespace KaraokeApp;

/// <summary>Android: один общий мини-плеер поверх экрана (как на iPhone), над нижней панелью; виден на страницах с MiniPlayerSpace.</summary>
static class GlobalMini
{
    static FrameLayout wrap;
    static MiniPlayer mp;
    static bool hooked;
    static Shell hookedShell;
    const double BoxH = 70;

    public static void Install()
    {
        try
        {
            var act = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
            var ctx = Application.Current?.Windows.FirstOrDefault()?.Handler?.MauiContext;
            var root = act?.FindViewById<ViewGroup>(Android.Resource.Id.Content);
            if (act == null || ctx == null || root == null) return;
            if (wrap != null && wrap.Parent == root) { Update(); return; }
            wrap = null;   // активность пересоздалась — строим заново
            mp = new MiniPlayer();
            mp.SetGlobal();
            var native = Microsoft.Maui.Platform.ElementExtensions.ToPlatform(mp, ctx);
            float d = act.Resources.DisplayMetrics.Density;
            wrap = new FrameLayout(act) { Visibility = ViewStates.Gone };
            if (BackdropBlur.Supported) wrap.AddView(new BackdropBlur(act, () => root.GetChildAt(0), 22), new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
            wrap.AddView(native, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
            root.AddView(wrap, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(BoxH * d))
            { Gravity = GravityFlags.Bottom, LeftMargin = (int)(16 * d), RightMargin = (int)(16 * d), BottomMargin = (int)(82 * d) });
            mp.Refresh();
            if (!hooked)
            {
                hooked = true;
                Playback.Changed += () => MainThread.BeginInvokeOnMainThread(Update);
            }
            if (Shell.Current != null && hookedShell != Shell.Current) { hookedShell = Shell.Current; Shell.Current.Navigated += (_, _) => MainThread.BeginInvokeOnMainThread(Update); }
            Update();
        }
        catch { }
    }

    public static void Update()
    {
        try
        {
            if (wrap == null) return;
            var page = Shell.Current?.CurrentPage;
            bool show = Playback.Track != null && MiniPlayerSpace.PageHas(page);
            if (show)
            {
                float d = wrap.Resources.DisplayMetrics.Density;
                if (wrap.LayoutParameters is FrameLayout.LayoutParams lp)
                {
                    int bm = (int)((GlobalTabBar.Shown ? 82 : 12) * d) + GlobalTabBar.Inset;
                    if (lp.BottomMargin != bm) { lp.BottomMargin = bm; wrap.LayoutParameters = lp; }
                }
                mp.Refresh();
                wrap.Visibility = ViewStates.Visible;
                wrap.BringToFront();
                GlobalTabBar.Raise();
            }
            else wrap.Visibility = ViewStates.Gone;
        }
        catch { }
    }
}
