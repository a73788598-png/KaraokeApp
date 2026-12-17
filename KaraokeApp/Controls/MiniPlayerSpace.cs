using KaraokeApp.Services;

namespace KaraokeApp.Controls;

/// <summary>
/// Место под мини-плеер на странице. iPhone: сам плеер ОДИН на всё приложение (Platforms/iOS/GlobalMini.cs), он лежит поверх нижней панели
/// и не зависит от вкладки; тут только пустое место, чтобы содержимое не пряталось под ним. Android: обычный мини-плеер на странице.
/// </summary>
public sealed class MiniPlayerSpace : ContentView
{
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Page, object> pages = new();

    /// <summary>Есть ли на странице место под общий мини-плеер (значит, там плеер показывается).</summary>
    public static bool PageHas(Page p) => p != null && pages.TryGetValue(p, out _);

    public MiniPlayerSpace()
    {
#if IOS || ANDROID
        HeightRequest = 80;
        InputTransparent = true;
        IsVisible = Playback.Track != null || OperatingSystem.IsAndroid();   // на Android место нужно и под нижнюю панель
        void Chg() => MainThread.BeginInvokeOnMainThread(() => IsVisible = Playback.Track != null || OperatingSystem.IsAndroid());
        Loaded += (_, _) =>
        {
            Playback.Changed -= Chg; Playback.Changed += Chg;
            IsVisible = Playback.Track != null || OperatingSystem.IsAndroid();
            Element e = Parent;
            while (e != null && e is not Page) e = e.Parent;
            if (e is Page pg) { try { pages.AddOrUpdate(pg, new object()); } catch { } }
            GlobalMini.Update();
        };
        Unloaded += (_, _) => Playback.Changed -= Chg;
#else
        Content = new MiniPlayer();
#endif
    }
}
