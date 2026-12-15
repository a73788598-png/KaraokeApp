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
            done = true;
        }
        catch { }
    }
}
