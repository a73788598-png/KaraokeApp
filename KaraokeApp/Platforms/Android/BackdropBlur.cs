using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Views;

namespace KaraokeApp;

/// <summary>
/// Android 12+: матовое стекло с настоящим размытием фона для нижней панели и мини-плеера (тот же приём, что у Vitrum:
/// содержимое экрана записывается в RenderNode с RenderEffect-размытием и рисуется под панелью — всё на GPU).
/// Это только размытие, без «жидкости». Ниже Android 12 — обычная плотная панель (Supported = false).
/// </summary>
public sealed class BackdropBlur : Android.Views.View
{
    public static bool Supported => Build.VERSION.SdkInt >= BuildVersionCodes.S;

    readonly Func<Android.Views.View> source;
    readonly float cornerPx, blurPx;
    RenderNode node;
    readonly int[] a = new int[2], b = new int[2];
    PreDraw listener;

    public BackdropBlur(Context ctx, Func<Android.Views.View> source, float cornerDp, float blurDp = 22) : base(ctx)
    {
        this.source = source;
        float d = ctx.Resources.DisplayMetrics.Density;
        cornerPx = cornerDp * d; blurPx = blurDp * d;
        OutlineProvider = new RoundOutline(cornerPx);
        ClipToOutline = true;
        SetWillNotDraw(false);
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        if (!Supported || Width <= 0 || Height <= 0 || !canvas.IsHardwareAccelerated) return;
        try
        {
            var src = source();
            if (src == null || src.Width == 0) return;
            node ??= new RenderNode("karablur");
            node.SetPosition(0, 0, Width, Height);
            node.SetRenderEffect(RenderEffect.CreateBlurEffect(blurPx, blurPx, Shader.TileMode.Clamp));
            GetLocationInWindow(a); src.GetLocationInWindow(b);
            var rc = node.BeginRecording();
            try
            {
                rc.DrawColor(Android.Graphics.Color.Argb(255, 10, 10, 15));
                rc.Translate(b[0] - a[0], b[1] - a[1]);
                src.Draw(rc);
            }
            finally { node.EndRecording(); }
            canvas.DrawRenderNode(node);
        }
        catch { }
    }

    protected override void OnAttachedToWindow()
    {
        base.OnAttachedToWindow();
        try { listener = new PreDraw(this); ViewTreeObserver.AddOnPreDrawListener(listener); } catch { }
    }

    protected override void OnDetachedFromWindow()
    {
        try { if (listener != null) ViewTreeObserver.RemoveOnPreDrawListener(listener); } catch { }
        listener = null;
        try { node?.Dispose(); } catch { }
        node = null;
        base.OnDetachedFromWindow();
    }

    /// <summary>Перерисовываем панель в каждом кадре, который запустил экран (а не мы сами) — так размытие следует за прокруткой без вечного цикла.</summary>
    sealed class PreDraw : Java.Lang.Object, ViewTreeObserver.IOnPreDrawListener
    {
        readonly BackdropBlur v; bool own;
        public PreDraw(BackdropBlur v) { this.v = v; }
        public bool OnPreDraw()
        {
            try
            {
                if (v.Visibility == ViewStates.Visible && v.IsShown)
                {
                    if (own) own = false;
                    else { own = true; v.Invalidate(); }
                }
            }
            catch { }
            return true;
        }
    }

    sealed class RoundOutline : ViewOutlineProvider
    {
        readonly float r;
        public RoundOutline(float r) { this.r = r; }
        public override void GetOutline(Android.Views.View view, Outline outline) => outline.SetRoundRect(0, 0, view.Width, view.Height, r);
    }
}
