using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class AccountPage : ContentPage
{
    public AccountPage() { InitializeComponent(); }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Profile.Changed += OnProfileChanged;
        Show();
        _ = Profile.RestoreAsync();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        Profile.Changed -= OnProfileChanged;
    }

    void OnProfileChanged() => Show();

    void Show()
    {
        bool inn = Account.IsSignedIn;
        InPanel.IsVisible = inn;
        OutPanel.IsVisible = !inn;
        HeadLabel.Text = inn ? "Ваш аккаунт" : "Вход в KaraNova";
        TagLabel.IsVisible = !inn;
        if (inn)
        {
            WhoLabel.Text = Profile.DisplayName;
            EmailLabel.Text = Account.Email;
            string via = Account.LoginVia;
            string ViaName(string v) => v switch { "google" => "Google", "email" => "Почта", "vk" => "ВКонтакте", "yandex" => "Яндекс ID", _ => "" };
            string prim = !string.IsNullOrEmpty(Account.PrimaryVia) ? Account.PrimaryVia : (!string.IsNullOrEmpty(via) ? via : "google");
            var more = new List<string>();
            if (prim != "vk" && SocialLogin.Has("vk")) more.Add("ВКонтакте");
            if (prim != "yandex" && SocialLogin.Has("yandex")) more.Add("Яндекс ID");
            var sb = new System.Text.StringBuilder();
            if (!string.IsNullOrEmpty(via)) sb.Append("Способ входа: " + ViaName(via) + "\n");
            sb.Append("Основной вход: " + ViaName(prim) + "\n");
            sb.Append("Запасные: " + (more.Count > 0 ? string.Join(", ", more) : "нет"));
            MethodLabel.Text = sb.ToString();
            bool vk = SocialLogin.Has("vk"), ya = SocialLogin.Has("yandex");
            LinkVk.Text = vk ? "Отвязать ВКонтакте" : "Добавить вход через ВК";
            LinkVk.BackgroundColor = vk ? Color.FromArgb("#2A2A38") : Color.FromArgb("#0077FF");
            LinkVk.ImageSource = vk ? null : "btn_vk.png";
            LinkYandex.Text = ya ? "Отвязать Яндекс ID" : "Добавить вход через Яндекс";
            LinkYandex.BackgroundColor = ya ? Color.FromArgb("#2A2A38") : Color.FromArgb("#FC3F1D");
            LinkYandex.ImageSource = ya ? null : "btn_yandex.png";
            // Через что вошли сейчас — ту кнопку не показываем
            LinkYandex.IsVisible = via != "yandex";
            LinkVk.IsVisible = via != "vk";
            // вошли через ВК или Яндекс — предлагаем добавить Google
            LinkGoogle.IsVisible = via == "yandex" || via == "vk";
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
        var mail = EmailEntry.Text.Trim();
        if (mail.Length > 254 || mail.Contains(' ') || mail.IndexOf('@') < 1 || mail.IndexOf('.', mail.IndexOf('@')) < 0)
        {
            Status.Text = "Проверьте адрес почты.";
            return false;
        }
        if (PassEntry.Text.Length > 200) { Status.Text = "Слишком длинный пароль."; return false; }
        return true;
    }

    async void OnGoogle(object s, EventArgs e)
    {
        try
        {
            Haptic.Tap();
            await Run(Account.SignInWithGoogleAsync);
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnGoogle: " + ex.Message); }
    }

    async void OnSignIn(object s, EventArgs e) { Haptic.Tap(); if (Valid()) { await Run(() => Account.SignInAsync(EmailEntry.Text.Trim(), PassEntry.Text)); PassEntry.Text = ""; } }
    async void OnSignUp(object s, EventArgs e) { Haptic.Tap(); if (Valid()) { await Run(() => Account.SignUpAsync(EmailEntry.Text.Trim(), PassEntry.Text)); PassEntry.Text = ""; } }

    async void OnReset(object s, EventArgs e)
    {
        try
        {
            Haptic.Tap();
            if (string.IsNullOrWhiteSpace(EmailEntry.Text)) { Status.Text = "Сначала введите почту."; return; }
            await Run(() => Account.ResetPasswordAsync(EmailEntry.Text.Trim()), "Письмо для смены пароля отправлено (проверьте и «Спам»).");
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnReset: " + ex.Message); }
    }

    void OnSignOut(object s, EventArgs e) { Haptic.Tap(); Account.SignOut(); Status.Text = "Вы вышли."; Show(); }
    async void OnVk(object s, EventArgs e) { Haptic.Tap(); await Run(() => SocialLogin.SignInAsync("vk", false)); }
    async void OnYandex(object s, EventArgs e) { Haptic.Tap(); await Run(() => SocialLogin.SignInAsync("yandex", false)); }
    async void OnLinkVk(object s, EventArgs e) => await Toggle("vk", "ВКонтакте");
    async void OnLinkGoogle(object s, EventArgs e)
    {
        try
        {
            Haptic.Tap();
            await DisplayAlert("Google", "Привязка Google к аккаунту появится в одном из следующих обновлений.", "Понятно");
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnLinkGoogle: " + ex.Message); }
    }
    async void OnLinkYandex(object s, EventArgs e) => await Toggle("yandex", "Яндекс ID");

    async Task Toggle(string prov, string name)
    {
        Haptic.Tap();
        if (SocialLogin.Has(prov))
        {
            if (!await DisplayAlert("Отвязать " + name + "?", "Запасной вход через " + name + " будет убран из приложения. Основной вход и ваши треки не изменятся.", "Отвязать", "Отмена")) return;
            SocialLogin.Unlink(prov);
            Status.Text = name + " отвязан.";
            Show();
            return;
        }
        await Run(() => SocialLogin.SignInAsync(prov, true), name + " добавлен как запасной вход.");
    }

    async void OnEditProfile(object s, EventArgs e)
    {
        try
        {
            Haptic.Tap();
            string pick = await DisplayActionSheet("Профиль", "Отмена", null, "Выбрать фото", "Изменить имя", Profile.HasAvatar ? "Убрать фото" : null);
            try
            {
                if (pick == "Выбрать фото")
                {
                    var f = await MediaPicker.Default.PickPhotoAsync(new MediaPickerOptions { Title = "Аватарка" });
                    if (f == null) return;
                    using var st = await f.OpenReadAsync();
                    await Profile.SetAvatarAsync(st);
                    Status.Text = CloudBackup.HasStores ? "Аватарка сохранена и скопирована на ваш диск." : "Аватарка сохранена. Подключите диск в «Резервной копии», чтобы она не потерялась.";
                }
                else if (pick == "Изменить имя")
                {
                    var n = await DisplayPromptAsync("Ваше имя", "Так вас будут видеть в приложении.", "Сохранить", "Отмена", "Имя", 40, Keyboard.Text, Profile.Name);
                    if (n == null) return;
                    Profile.SetName(n);
                    Status.Text = "Имя сохранено.";
                }
                else if (pick == "Убрать фото")
                {
                    Profile.RemoveAvatar();
                    Status.Text = "Фото убрано.";
                }
            }
            catch (Exception ex) { Status.Text = "Не получилось: " + ex.Message; }
            Show();
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnEditProfile: " + ex.Message); }
    }

    async void OnBackup(object s, EventArgs e) { Haptic.Tap(); try { await Shell.Current.GoToAsync("backup"); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }
    async void OnBack(object s, EventArgs e) { try { await Shell.Current.GoToAsync(".."); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }
}
