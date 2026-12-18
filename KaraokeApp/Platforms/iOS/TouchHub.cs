using CoreGraphics;
using Foundation;
using UIKit;

namespace KaraokeApp;

/// <summary>Своё приложение UIApplication: видит ВСЕ касания экрана (как DispatchTouchEvent на Android), ничего не перехватывая.
/// Нужно для глазок Карателя (следят за пальцем везде, даже при прокрутке) и для долгого нажатия на вкладки.</summary>
[Register("KaraApp")]
public class KaraApp : UIApplication
{
    public override void SendEvent(UIEvent uievent)
    {
        base.SendEvent(uievent);
        try { if (uievent.Type == UIEventType.Touches) TouchHub.Feed(uievent); } catch { }
    }
}

static class TouchHub
{
    /// <summary>Точка в координатах окна и фаза касания (первого пальца).</summary>
    public static event Action<CGPoint, UITouchPhase> Touch;

    public static void Feed(UIEvent evt)
    {
        var t = evt.AllTouches?.AnyObject as UITouch;
        if (t == null) return;
        var win = t.Window;
        if (win == null) return;
        var pt = t.LocationInView(win);
        var h = Touch;
        if (h == null) return;
        var ph = t.Phase;
        // каждый подписчик отдельно: исключение одного не ломает остальных (глазки, меню вкладок, PageRevive)
        foreach (Action<CGPoint, UITouchPhase> d in h.GetInvocationList()) { try { d(pt, ph); } catch { } }
    }
}
