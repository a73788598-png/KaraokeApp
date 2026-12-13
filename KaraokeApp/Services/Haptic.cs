namespace KaraokeApp.Services;

/// <summary>Лёгкая вибрация-отклик на нажатия.</summary>
public static class Haptic
{
    public static void Tap() => Do(HapticFeedbackType.Click);
    public static void Press() => Do(HapticFeedbackType.LongPress);

    static void Do(HapticFeedbackType t)
    {
        try { MainThread.BeginInvokeOnMainThread(() => { try { HapticFeedback.Default.Perform(t); } catch { } }); }
        catch { }
    }
}
