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

    sealed class BackCb : AndroidX.Activity.OnBackPressedCallback
    {
        public BackCb() : base(true) { }
        public override void HandleOnBackPressed() { try { if (back == null || !back()) Hide(); } catch { Hide(); } }
    }

    public static bool Show(VisualElement element, Func<bool> onBack)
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
            host.AddView(native, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
            root.AddView(host, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
            host.BringToFront();
            back = onBack;
            if (act is AndroidX.Activity.ComponentActivity ca) { cb = new BackCb(); ca.OnBackPressedDispatcher.AddCallback(cb); }
            return true;
        }
        catch (Exception ex) { Dbg.Log("шторка", "Android: не показал: " + ex.Message); return false; }
    }

    public static void Hide()
    {
        try
        {
            try { cb?.Remove(); } catch { }
            cb = null; back = null;
            var h = host; host = null;
            if (h != null) { (h.Parent as ViewGroup)?.RemoveView(h); h.Dispose(); }
        }
        catch { }
    }
}
