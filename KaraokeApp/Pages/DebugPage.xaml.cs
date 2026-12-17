using KaraokeApp.Services;

namespace KaraokeApp.Pages;

/// <summary>Debug settings: журнал того, что происходит в приложении. Можно скопировать и прислать разработчику.</summary>
public partial class DebugPage : ContentPage
{
    public DebugPage()
    {
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Dbg.Log("debug", "открыта страница Debug: " + Dbg.Snapshot());
        Fill();
    }

    void Fill()
    {
        var head = "=== KaraNova debug ===\n" + Dbg.Snapshot() + "\n";
#if IOS
        if (!string.IsNullOrEmpty(KaraokeApp.PageRevive.LastFix)) head += "Последняя починка пустой страницы: " + KaraokeApp.PageRevive.LastFix + "\n";
#endif
#if IOS
        head += "Фон: " + (BgJob.Diag ?? "—") + "\n";
#endif
        head += "Голос: " + KaratelVoice.LastSource + "; режим " + KaratelVoice.Mode + "; голос " + KaratelVoice.Voice + "; слово «Кара»: " + (KaratelVoice.Wake ? WakeWord.State : "выкл") + "\n";
        head += "Последнее состояние фоновой задачи: " + Preferences.Get("bg_last", "—") + "\n=====================\n";
        Body.Text = head + Dbg.Text();
        Dispatcher.Dispatch(async () => { await Task.Delay(120); try { await Scroll.ScrollToAsync(0, Math.Max(0, Body.Height), false); } catch { } });
    }

    async void OnCopy(object s, EventArgs e)
    {
        Haptic.Tap();
        await Clipboard.Default.SetTextAsync(Body.Text ?? "");
        await DisplayAlert("Debug", "Скопировано. Вставь в чат разработчику.", "Ок");
    }

    void OnRefresh(object s, EventArgs e) { Haptic.Tap(); Fill(); }

    void OnClear(object s, EventArgs e) { Haptic.Tap(); Dbg.Clear(); Fill(); }

    async void OnBack(object s, EventArgs e) { Haptic.Tap(); await Shell.Current.GoToAsync(".."); }
}
