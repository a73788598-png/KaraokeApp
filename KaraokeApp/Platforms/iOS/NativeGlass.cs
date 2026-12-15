using System.Runtime.InteropServices;
using ObjCRuntime;
using UIKit;

namespace KaraokeApp;

/// <summary>
/// Системное стекло под содержимым: UIGlassEffect («жидкое стекло», iOS 26+) или обычное размытие на старых iOS.
/// Подход заимствован из LocalEX (NativeGlassHandler): стекло ставится под содержимым, нажатия его не трогают.
/// </summary>
static class NativeGlass
{
    const int Tag = 9317;

    [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
    static extern IntPtr MsgSendNInt(IntPtr receiver, IntPtr selector, nint arg);
    [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
    static extern void MsgSendPtr(IntPtr receiver, IntPtr selector, IntPtr arg);
    [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
    static extern void MsgSendBool(IntPtr receiver, IntPtr selector, byte arg);
    [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
    static extern byte MsgSendSel(IntPtr receiver, IntPtr selector, IntPtr arg);

    static bool Responds(IntPtr receiver, string selector) =>
        receiver != IntPtr.Zero && MsgSendSel(receiver, Selector.GetHandle("respondsToSelector:"), Selector.GetHandle(selector)) != 0;

    static UIVisualEffect MakeEffect(float tint)
    {
        try
        {
            if (UIDevice.CurrentDevice.CheckSystemVersion(26, 0))
            {
                var cls = Class.GetHandle("UIGlassEffect");
                if (cls != IntPtr.Zero)
                {
                    var h = MsgSendNInt(cls, Selector.GetHandle("effectWithStyle:"), 0);
                    if (h != IntPtr.Zero && Responds(h, "setTintColor:"))
                        MsgSendPtr(h, Selector.GetHandle("setTintColor:"), UIColor.FromWhiteAlpha(1f, tint).Handle);
                    // как в Telegram: UIGlassEffect.isInteractive — стекло «тянется» и пружинит под пальцем
                    // отключено: интерактивное стекло перехватывало касание, и кнопка «назад» не нажималась
                    if (h != IntPtr.Zero && Responds(h, "setInteractive:"))
                        MsgSendBool(h, Selector.GetHandle("setInteractive:"), 0);
                    if (h != IntPtr.Zero && Runtime.GetNSObject<UIVisualEffect>(h) is { } glass) return glass;
                }
            }
        }
        catch { }
        return UIBlurEffect.FromStyle(UIBlurEffectStyle.SystemUltraThinMaterialDark);
    }

    sealed class GlassView : UIVisualEffectView
    {
        readonly double corner;   // < 0 — круг (радиус = половина меньшей стороны)
        public GlassView(UIVisualEffect e, double corner) : base(e) { this.corner = corner; }
        public override void LayoutSubviews()
        {
            base.LayoutSubviews();
            double r = corner < 0 ? Math.Min(Bounds.Width, Bounds.Height) / 2 : Math.Min(corner, Math.Min(Bounds.Width, Bounds.Height) / 2);
            Layer.CornerRadius = (nfloat)r;
            Layer.CornerCurve = CoreAnimation.CACornerCurve.Continuous;
            ClipsToBounds = true;
        }
    }

    static void Squish(UIView glass, bool down)
    {
        try
        {
            UIView.AnimateNotify(down ? 0.22 : 0.5, 0, down ? 0.8 : 0.45, down ? 0.6 : 0.8,
                UIViewAnimationOptions.AllowUserInteraction | UIViewAnimationOptions.BeginFromCurrentState,
                () => glass.Transform = down ? CoreGraphics.CGAffineTransform.MakeScale(1.14f, 1.14f) : CoreGraphics.CGAffineTransform.MakeIdentity(),
                null);
        }
        catch { }
    }

    /// <summary>Ставит стекло под всё содержимое вида. corner &lt; 0 — круглое.</summary>
    public static void Attach(UIView pv, double corner, float tint = 0.04f)
    {
        try
        {
            if (pv == null) return;
            if (pv.ViewWithTag(Tag) is GlassView old && old.Superview == pv) { pv.SendSubviewToBack(old); return; }
            var ev = new GlassView(MakeEffect(tint), corner)
            {
                Tag = Tag,
                UserInteractionEnabled = false,  // интерактивное стекло само ловит касание и тянется; нажатия доходят до кнопки по цепочке ответчиков
                AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight,
                Frame = pv.Bounds,
                OverrideUserInterfaceStyle = UIUserInterfaceStyle.Dark
            };
            pv.InsertSubview(ev, 0);
            // «слайм» как в Telegram, но своими силами: стекло не ловит касания, а кнопка сама сообщает о нажатии
            if (pv is UIControl ctl)
            {
                ctl.AddTarget((s, e) => Squish(ev, true), UIControlEvent.TouchDown | UIControlEvent.TouchDragEnter);
                ctl.AddTarget((s, e) => Squish(ev, false), UIControlEvent.TouchUpInside | UIControlEvent.TouchUpOutside | UIControlEvent.TouchCancel | UIControlEvent.TouchDragExit);
            }
        }
        catch { }
    }
}
