using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class AccountPage : ContentPage
{
    public AccountPage() { InitializeComponent(); }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Show();
    }

    void Show()
    {
        bool inn = Account.IsSignedIn;
        InPanel.IsVisible = inn;
        OutPanel.IsVisible = !inn;
        HeadLabel.Text = inn ? "Ваш аккаунт" : "Вход в KaraNova";
        TagLabel.IsVisible = !inn;
        if (inn)
        {
            WhoLabel.Text = KaraokeApp.Controls.AvatarButton.NameFrom(Account.Email);
            EmailLabel.Text = Account.Email;
            MethodLabel.Text = "Сейчас вы входите по почте или через Google: " + Account.Email;
        }
    }

    async Task Run(Func<Task> act, string ok = null)
    {
        Status.Text = "";
        Busy.IsVisible = Busy.IsRunning = true;
        try
        {
            await act();
            if (ok != null) Status.Text = ok;
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        Busy.IsVisible = Busy.IsRunning = false;
        Show();
    }

    bool Valid()
    {
        if (string.IsNullOrWhiteSpace(EmailEntry.Text) || string.IsNullOrEmpty(PassEntry.Text))
        {
            Status.Text = "Введите почту и пароль.";
            return false;
        }
        return true;
    }

    async void OnGoogle(object s, EventArgs e)
    {
        Haptic.Tap();
        await Run(Account.SignInWithGoogleAsync);
    }

    async void OnSignIn(object s, EventArgs e) { Haptic.Tap(); if (Valid()) { await Run(() => Account.SignInAsync(EmailEntry.Text, PassEntry.Text)); PassEntry.Text = ""; } }
    async void OnSignUp(object s, EventArgs e) { Haptic.Tap(); if (Valid()) { await Run(() => Account.SignUpAsync(EmailEntry.Text, PassEntry.Text)); PassEntry.Text = ""; } }

    async void OnReset(object s, EventArgs e)
    {
        Haptic.Tap();
        if (string.IsNullOrWhiteSpace(EmailEntry.Text)) { Status.Text = "Сначала введите почту."; return; }
        await Run(() => Account.ResetPasswordAsync(EmailEntry.Text), "Письмо для смены пароля отправлено (проверьте и «Спам»).");
    }

    void OnSignOut(object s, EventArgs e) { Haptic.Tap(); Account.SignOut(); Status.Text = "Вы вышли."; Show(); }
    async void OnBackup(object s, EventArgs e) { Haptic.Tap(); await Shell.Current.GoToAsync("backup"); }
    async void OnBack(object s, EventArgs e) => await Shell.Current.GoToAsync("..");
}
