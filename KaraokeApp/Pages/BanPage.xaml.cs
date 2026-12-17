using KaraokeApp.Services;

namespace KaraokeApp.Pages;

/// <summary>Экран «Доступ ограничен»: причина, срок и ссылка «Это ошибка? Написать».</summary>
public partial class BanPage : ContentPage
{
    public BanPage() { InitializeComponent(); }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        var b = Stats.Ban;
        ReasonLabel.Text = b?.Reason ?? "Доступ ограничен";
        UntilLabel.Text = b == null ? "" : b.Perm ? "Ограничение: навсегда" : "До " + DateTimeOffset.FromUnixTimeSeconds(b.Until).LocalDateTime.ToString("d MMMM, HH:mm");
    }

    protected override void OnDisappearing() { base.OnDisappearing(); Stats.BanPageClosed(); }

    async void OnWrite(object sender, TappedEventArgs e)
    {
        try { await Browser.Default.OpenAsync("https://t.me/lokkerrrr", BrowserLaunchMode.External); } catch { }
    }

    async void OnClose(object sender, EventArgs e) { try { await Shell.Current.GoToAsync(".."); } catch { } }
}
