using CoreGraphics;
using Foundation;
using UIKit;

namespace KaraokeApp;

/// <summary>Централизованная доставка касаний окна для распознавания удержания и ведения пальца по меню.</summary>
[Register("KaraApp")]
public class KaraApp : UIApplication
{
    public override void SendEvent(UIEvent uievent)
    {
        base.SendEvent(uievent);
        try
        {
            if (uievent.Type == UIEventType.Touches)
                TouchHub.Feed(uievent);
        }
        catch { }
    }
}

static class TouchHub
{
    public static event Action<CGPoint, UITouchPhase> Touch;

    public static void Feed(UIEvent evt)
    {
        var touches = evt.AllTouches?.ToArray<UITouch>();
        if (touches == null || touches.Length == 0) return;
        // Для меню используем одно активное касание. Дополнительные пальцы не должны
        // случайно переключать пункт или завершать жест первого пальца.
        var touch = touches.FirstOrDefault(t => t.Phase is UITouchPhase.Began or UITouchPhase.Moved or UITouchPhase.Ended or UITouchPhase.Cancelled);
        if (touch == null) return;
        var window = touch.Window;
        if (window == null) return;
        var point = touch.LocationInView(window);
        var handlers = Touch;
        if (handlers == null) return;
        foreach (Action<CGPoint, UITouchPhase> handler in handlers.GetInvocationList())
        {
            try { handler(point, touch.Phase); }
            catch { }
        }
    }
}
