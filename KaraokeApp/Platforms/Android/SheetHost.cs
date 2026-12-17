using Android.Views;
using Android.Widget;
using KaraokeApp.Services;

namespace KaraokeApp;

/// <summary>
/// Android: показывает шторку (Каратель, выбор устройства) ПОВЕРХ текущего экрана, как на iPhone — прошлая страница
/// остаётся видна под затемнением. Раньше это была непрозрачная модальная страница (чёрный фон).
/// </summary>
static class SheetHost
{
    static FrameLayout host;
    static Func<bool> back;
    static BackCb cb;
    static Android.OS.Handler poll;
    static Java.Lang.IRunnable pollRun;
    static SoftInput prevMode;
    static double lastKb;

    sealed class BackCb : AndroidX.Activity.OnBackPressedCallback
    {
        public BackCb() : base(true) { }
        public override void HandleOnBackPressed() { try { if (back == null || !back()) Hide(); } catch { Hide(); } }
    }

    public static bool Show(VisualElement element, Func<bool> onBack, Action<double> onKeyboard = null)
    {
        try
        {
            var act = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
            var ctx = Application.Current?.Windows.FirstOrDefault()?.Handler?.MauiContext;
            var root = act?.FindViewById<ViewGroup>(Android.Resource.Id.Content);
            if (act == null || ctx == null || root == null) return false;
            Hide();
            var native = Microsoft.Maui.Platform.ElementExtensions.ToPlatform(element, ctx);
            host = new FrameLayout(act) { Elevation = 2000f * act.Resources.DisplayMetrics.Density };
            host.SetBackgroundColor(Android.Graphics.Color.Transparent);
            host.AddView(native, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
            root.AddView(host, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
            host.BringToFront();
            back = onBack;
            if (onKeyboard != null) StartKeyboardWatch(act, onKeyboard);
            if (act is AndroidX.Activity.ComponentActivity ca) { cb = new BackCb(); ca.OnBackPressedDispatcher.AddCallback(cb); }
            return true;
        }
        catch (Exception ex) { Dbg.Log("шторка", "Android: не показал: " + ex.Message); return false; }
    }

    // Окно НЕ двигается клавиатурой (AdjustNothing) — высоту клавиатуры читаем сами и сдвигаем шторку точно (dp)
    static void StartKeyboardWatch(Android.App.Activity act, Action<double> cb2)
    {
        try
        {
            prevMode = act.Window.Attributes.SoftInputMode;
            act.Window.SetSoftInputMode(SoftInput.AdjustNothing);
            lastKb = 0;
            float dens = act.Resources.DisplayMetrics.Density;
            var decor = act.Window.DecorView;
            poll = new Android.OS.Handler(Android.OS.Looper.MainLooper);
            pollRun = new Java.Lang.Runnable(() =>
            {
                try
                {
                    if (host == null) return;
                    double px = 0;
                    if (Android.OS.Build.VERSION.SdkInt >= Android.OS.BuildVersionCodes.R)
                    {
                        var ins = decor.RootWindowInsets;
                        if (ins != null) px = ins.GetInsets(WindowInsets.Type.Ime()).Bottom;
                        if (ins != null && px > 0) px -= ins.GetInsets(WindowInsets.Type.NavigationBars()).Bottom;   // панель навигации под клавиатурой уже входит в её высоту
                    }
                    else
                    {
                        var r = new Android.Graphics.Rect(); decor.GetWindowVisibleDisplayFrame(r);
                        double d = decor.Height - r.Bottom; px = d > decor.Height * 0.15 ? d : 0;
                    }
                    double kb = Math.Max(0, px) / dens;
                    if (Math.Abs(kb - lastKb) > 2) { lastKb = kb; cb2(kb); }
                }
                catch { }
                if (host != null) poll.PostDelayed(pollRun, 80);
            });
            poll.PostDelayed(pollRun, 80);
        }
        catch { }
    }

    public static void Hide()
    {
        try
        {
            try
            {
                if (poll != null && pollRun != null) poll.RemoveCallbacks(pollRun);
                poll = null; pollRun = null;
                var a = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
                if (a != null && prevMode != 0) { a.Window.SetSoftInputMode(prevMode); prevMode = 0; }
            }
            catch { }
            try { cb?.Remove(); } catch { }
            cb = null; back = null;
            var h = host; host = null;
            if (h != null) { (h.Parent as ViewGroup)?.RemoveView(h); h.Dispose(); }
        }
        catch { }
    }
}
