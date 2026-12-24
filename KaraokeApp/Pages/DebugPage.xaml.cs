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
        head += "Последний сбой: " + Preferences.Get("last_crash", "—") + "\n";
        head += "Проблема фоновой работы: " + Preferences.Get("last_bg_problem", "—") + "\n";
        head += "Последнее состояние фоновой задачи: " + Preferences.Get("bg_last", "—") + "\n=====================\n";
        Body.Text = Dbg.Redact(head) + Dbg.Text();
        Dispatcher.Dispatch(async () => { await Task.Delay(120); try { await Scroll.ScrollToAsync(0, Math.Max(0, Body.Height), false); } catch { } });
    }

    async void OnCopy(object s, EventArgs e)
    {
        try
        {
            Haptic.Tap();
            // чат обрезает длинную вставку с конца — поэтому копируем шапку + ПОСЛЕДНИЕ строки (самое свежее), не больше ~4500 знаков
            var t = Dbg.Redact(Body.Text ?? "");   // секреты в буфер не попадают
            if (t.Length > 32000)
            {
                int cut = t.IndexOf("=====================", StringComparison.Ordinal);
                string head = cut > 0 ? t.Substring(0, Math.Min(cut, 900)) : "";
                string tail = t.Substring(t.Length - 30000);
                int nl = tail.IndexOf('\n'); if (nl >= 0) tail = tail.Substring(nl + 1);
                t = head + "\n…(старые строки опущены)…\n" + tail;
            }
            try
            {
                await Clipboard.Default.SetTextAsync(t);
                await DisplayAlert("Debug", "Скопировано. Вставь в чат разработчику.", "Ок");
            }
            catch (Exception ex) { Dbg.Log("debug", "копирование: " + ex.Message); }
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnCopy: " + ex.Message); }
    }

    void OnRefresh(object s, EventArgs e) { Haptic.Tap(); Fill(); }

    async void OnClear(object s, EventArgs e)
    {
        try
        {
            Haptic.Tap();
            try
            {
                if (!await DisplayAlert("Стереть логи?", "Журнал будет удалён без возможности восстановления.", "Стереть", "Отмена")) return;
                Dbg.Clear(); Fill();
            }
            catch (Exception ex) { Dbg.Log("debug", "стирание: " + ex.Message); }
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnClear: " + ex.Message); }
    }

    async void OnBack(object s, EventArgs e) { Haptic.Tap(); try { await Shell.Current.GoToAsync(".."); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }
}
