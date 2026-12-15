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
                            if (v is UIButton b && Math.Abs(b.Frame.Width - 44) < 1.5 && Math.Abs(b.Frame.Height - 44) < 1.5 && b.Frame.X > w.Bounds.Width / 2)
                            { b.Hidden = true; b.Alpha = 0; b.UserInteractionEnabled = false; return; }
                            foreach (var c in v.Subviews) Walk(c, d + 1);
                        }
                        Walk(w, 0);
                    }
        }
        catch { }
    }

    static void Dump()
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            void Walk(UIView v, int d)
            {
                if (d > 7) return;
                var f = v.Frame;
                if (d <= 2 || f.Width <= 120 || v is UIButton || v.GetType().Name.Contains("Button") || v.GetType().Name.Contains("Dismiss") || v.GetType().Name.Contains("Glass"))
                    sb.AppendLine(new string(' ', d * 2) + v.GetType().FullName + " " + (int)f.X + "," + (int)f.Y + " " + (int)f.Width + "x" + (int)f.Height + (v.Hidden ? " H" : ""));
                foreach (var c in v.Subviews) Walk(c, d + 1);
            }
            foreach (var scene in UIApplication.SharedApplication.ConnectedScenes)
                if (scene is UIWindowScene ws)
                    foreach (var w in ws.Windows) { sb.AppendLine("WINDOW " + w.GetType().FullName + " lvl=" + w.WindowLevel); Walk(w, 1); }
            var txt = sb.ToString();
            if (txt.Length > 12000) txt = txt.Substring(0, 12000);
            UIPasteboard.General.String = txt;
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
            // ВРЕМЕННАЯ диагностика: что за кружок «×» над клавиатурой. Дерево видов копируется в буфер обмена при показе клавиатуры.
            Foundation.NSNotificationCenter.DefaultCenter.AddObserver(UIKeyboard.DidShowNotification, _ =>
            {
                Foundation.NSTimer.CreateScheduledTimer(0.05, __ => HideFloater());
                Foundation.NSTimer.CreateScheduledTimer(0.4, __ => HideFloater());
                Foundation.NSTimer.CreateScheduledTimer(0.5, __ => Dump());
            });
            done = true;
        }
        catch { }
    }
}
