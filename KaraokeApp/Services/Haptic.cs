namespace KaraokeApp.Services;

/// <summary>Лёгкая вибрация-отклик на нажатия.</summary>
public static class Haptic
{
    public static void Tap() => Do(HapticFeedbackType.Click);
    public static void Press() => Do(HapticFeedbackType.LongPress);

    /// <summary>Лёгкий «тик» при движении ползунка (каждый процент).</summary>
    public static void Tick()
    {
        try
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                try
                {
#if IOS
                    tickGen ??= new UIKit.UISelectionFeedbackGenerator();
                    tickGen.SelectionChanged();
                    tickGen.Prepare();
#else
                    HapticFeedback.Default.Perform(HapticFeedbackType.Click);
#endif
                }
                catch { }
            });
        }
        catch { }
    }
#if IOS
    static UIKit.UISelectionFeedbackGenerator tickGen;
#endif

    static long lastTicks;
    static void Do(HapticFeedbackType t)
    {
        long now = Environment.TickCount64;
        if (now - lastTicks < 150) return; // не дублируем (нажатие + обработчик)
        lastTicks = now;
        try { MainThread.BeginInvokeOnMainThread(() => { try { HapticFeedback.Default.Perform(t); } catch { } }); }
        catch { }
    }
}
