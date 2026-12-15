using UIKit;

namespace KaraokeApp;

/// <summary>Клавиатура убирается касанием по экрану (мимо поля) и прокруткой списка — без кнопки-крестика.</summary>
static class KeyboardDismiss
{
    static bool done;

    sealed class Del : UIGestureRecognizerDelegate
    {
        public override bool ShouldReceiveTouch(UIGestureRecognizer recognizer, UITouch touch)
        {
            var v = touch.View;
            while (v != null)
            {
                if (v is UITextField || v is UITextView || v is UIButton || v is UISlider || v is UISwitch) return false;
                v = v.Superview;
            }
            return true;
        }
        public override bool ShouldRecognizeSimultaneously(UIGestureRecognizer gestureRecognizer, UIGestureRecognizer other) => true;
    }

    /// <summary>Системный круглый стеклянный «×» над клавиатурой (iOS 26) живёт в окне клавиатуры, не в нашем: прячем его.</summary>
    static void HideFloater()
    {
        try
        {
            foreach (var scene in UIApplication.SharedApplication.ConnectedScenes)
                if (scene is UIWindowScene ws)
                    foreach (var w in ws.Windows)
                    {
                        if (w.GetType().FullName.Contains("StickerOverlay") || w.WindowLevel < 1) continue;
                        void Walk(UIView v, int d)
                        {
                            if (d > 6) return;
                            var tn = v.GetType().Name;
                            if (v is UIButton || tn.Contains("Button") || tn.Contains("Dismiss"))
                            { v.Hidden = true; v.Alpha = 0; v.UserInteractionEnabled = false; return; }
                            foreach (var c in v.Subviews) Walk(c, d + 1);
                        }
                        Walk(w, 0);
                    }
        }
        catch { }
    }

    public static void Install()
    {
        if (done) return;
        try
        {
            UIWindow win = null;
            foreach (var scene in UIApplication.SharedApplication.ConnectedScenes)
                if (scene is UIWindowScene ws) { win = ws.Windows.FirstOrDefault(w => w.IsKeyWindow) ?? ws.Windows.FirstOrDefault(); if (win != null) break; }
            if (win == null) return;
            var tap = new UITapGestureRecognizer(() => win.EndEditing(true))
            {
                CancelsTouchesInView = false,
                Delegate = new Del()
            };
            win.AddGestureRecognizer(tap);
            // прячем все системные кнопки над клавиатурой
            Foundation.NSNotificationCenter.DefaultCenter.AddObserver(UIKeyboard.DidShowNotification, _ =>
            {
                Foundation.NSTimer.CreateScheduledTimer(0.05, __ => HideFloater());
                Foundation.NSTimer.CreateScheduledTimer(0.4, __ => HideFloater());
                Foundation.NSTimer.CreateScheduledTimer(1.0, __ => HideFloater());
            });
            done = true;
        }
        catch { }
    }
}
