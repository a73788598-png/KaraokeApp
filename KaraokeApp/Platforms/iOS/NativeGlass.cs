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
    static extern IntPtr MsgSend0(IntPtr receiver, IntPtr selector);
    [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
    static extern byte MsgSendSel(IntPtr receiver, IntPtr selector, IntPtr arg);

    static bool Responds(IntPtr receiver, string selector) =>
        receiver != IntPtr.Zero && MsgSendSel(receiver, Selector.GetHandle("respondsToSelector:"), Selector.GetHandle(selector)) != 0;

    static UIVisualEffect MakeEffect(float tint, bool interactive)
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
                    // интерактивное стекло (как в Telegram) только для плашек: касание попадает в стекло, а жесты плашки (тап) получают его по цепочке
                    if (h != IntPtr.Zero && Responds(h, "setInteractive:"))
                        MsgSendBool(h, Selector.GetHandle("setInteractive:"), (byte)(interactive ? 1 : 0));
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

    sealed class PressDel : UIGestureRecognizerDelegate
    {
        public override bool ShouldRecognizeSimultaneously(UIGestureRecognizer a, UIGestureRecognizer b) => true;
        public override bool ShouldRequireFailureOfGestureRecognizer(UIGestureRecognizer a, UIGestureRecognizer b) => false;
        public override bool ShouldBeRequiredToFailByGestureRecognizer(UIGestureRecognizer a, UIGestureRecognizer b) => false;
    }

    /// <summary>Пружинистое «растяжение» под пальцем: маленькие кнопки растут сильнее, широкие плашки — на несколько пунктов.</summary>
    static void Squish(UIView glass, UIView host, bool down)
    {
        try
        {
            double big = Math.Max(host.Bounds.Width, host.Bounds.Height);
            float k = (float)(1.0 + Math.Min(0.14, 9.0 / Math.Max(30.0, big)));
            float kx = k, ky = 1f + (k - 1f) * 0.8f;   // чуть сильнее по горизонтали — «желе»
            UIView.AnimateNotify(down ? 0.22 : 0.5, 0, down ? 0.8 : 0.45, down ? 0.6 : 0.8,
                UIViewAnimationOptions.AllowUserInteraction | UIViewAnimationOptions.BeginFromCurrentState,
                () => glass.Transform = down ? CoreGraphics.CGAffineTransform.MakeScale(kx, ky) : CoreGraphics.CGAffineTransform.MakeIdentity(),
                null);
        }
        catch { }
    }

    /// <summary>
    /// Настоящая системная стеклянная кнопка iOS 26 (UIButtonConfiguration.glass): растягивается и пружинит под пальцем, как в Telegram,
    /// и сама нормально принимает нажатия, потому что содержимое лежит ВНУТРИ стекла. false — не получилось (старая iOS), нужен запасной вариант.
    /// </summary>
    public static bool TryGlassButton(UIButton btn, string iconName, double iconSide = 20)
    {
        try
        {
            if (btn == null || !UIDevice.CurrentDevice.CheckSystemVersion(26, 0)) return false;
            var cls = Class.GetHandle("UIButtonConfiguration");
            if (cls == IntPtr.Zero || !Responds(cls, "glassButtonConfiguration")) return false;
            var cfg = MsgSend0(cls, Selector.GetHandle("glassButtonConfiguration"));
            if (cfg == IntPtr.Zero) return false;
            var img = IosTabs.Icon(iconName, iconSide);
            if (img == null) return false;
            MsgSendPtr(cfg, Selector.GetHandle("setImage:"), img.Handle);
            MsgSendPtr(cfg, Selector.GetHandle("setBaseForegroundColor:"), UIColor.White.Handle);
            btn.SetImage(null, UIControlState.Normal);
            MsgSendPtr(btn.Handle, Selector.GetHandle("setConfiguration:"), cfg);
            btn.BackgroundColor = UIColor.Clear;
            return true;
        }
        catch { return false; }
    }

    /// <summary>Ставит стекло под всё содержимое вида. corner &lt; 0 — круглое.</summary>
    public static void Attach(UIView pv, double corner, float tint = 0.04f, bool interactive = false)
    {
        try
        {
            if (pv == null) return;
            if (pv.ViewWithTag(Tag) is GlassView old && old.Superview == pv) { pv.SendSubviewToBack(old); return; }
            var ev = new GlassView(MakeEffect(tint, interactive), corner)
            {
                Tag = Tag,
                UserInteractionEnabled = interactive,  // интерактивное стекло само ловит касание и тянется; нажатия доходят до кнопки по цепочке ответчиков
                AutoresizingMask = UIViewAutoresizing.FlexibleWidth | UIViewAutoresizing.FlexibleHeight,
                Frame = pv.Bounds,
                OverrideUserInterfaceStyle = UIUserInterfaceStyle.Dark
            };
            pv.InsertSubview(ev, 0);
            // «слайм» как в Telegram, но своими силами: стекло не ловит касания, а кнопка сама сообщает о нажатии
            if (pv is UIControl ctl)
            {
                ctl.AddTarget((s, e) => Squish(ev, pv, true), UIControlEvent.TouchDown | UIControlEvent.TouchDragEnter);
                ctl.AddTarget((s, e) => Squish(ev, pv, false), UIControlEvent.TouchUpInside | UIControlEvent.TouchUpOutside | UIControlEvent.TouchCancel | UIControlEvent.TouchDragExit);
            }
            else if (!interactive)
            {
                // плашки без собственной кнопки (мини-плеер, поле поиска, баннеры): пружинит под пальцем, касания не забирает
                var press = new UILongPressGestureRecognizer(r =>
                {
                    if (r.State == UIGestureRecognizerState.Began) Squish(ev, pv, true);
                    else if (r.State == UIGestureRecognizerState.Ended || r.State == UIGestureRecognizerState.Cancelled || r.State == UIGestureRecognizerState.Failed) Squish(ev, pv, false);
                }) { MinimumPressDuration = 0.0, CancelsTouchesInView = false, DelaysTouchesBegan = false, DelaysTouchesEnded = false, Delegate = new PressDel() };
                pv.AddGestureRecognizer(press);
            }
        }
        catch { }
    }
}
