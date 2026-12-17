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
        bool hard = b?.Hard == true;
        CloseBtn.IsVisible = !hard;
        InfoLabel.Text = hard
            ? "Приложение недоступно на этом устройстве: музыка, караоке и остальные функции отключены."
            : "Скачанные треки и караоке работают как обычно. Закрыты только функции, которым нужен наш сервер: статистика, Каратель, озвучка.";
        TitleLabel.Text = hard ? "Доступ закрыт" : "Доступ ограничен";
        UntilLabel.Text = b == null ? "" : b.Perm ? "Ограничение: навсегда" : "До " + DateTimeOffset.FromUnixTimeSeconds(b.Until).LocalDateTime.ToString("d MMMM, HH:mm");
    }

    protected override bool OnBackButtonPressed() => Stats.HardBanned || base.OnBackButtonPressed();

    protected override void OnDisappearing() { base.OnDisappearing(); Stats.BanPageClosed(); }

    async void OnWrite(object sender, TappedEventArgs e)
    {
        try { await Browser.Default.OpenAsync("https://t.me/lokkerrrr", BrowserLaunchMode.External); } catch { }
    }

    async void OnClose(object sender, EventArgs e) { try { await Shell.Current.GoToAsync(".."); } catch { } }
}
