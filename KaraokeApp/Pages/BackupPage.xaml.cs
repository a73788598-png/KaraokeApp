using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class BackupPage : ContentPage
{
    readonly Dictionary<string, string> freeText = new();
    bool loading;

    public BackupPage() { InitializeComponent(); }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        CloudBackup.Changed += OnChanged;
        loading = true;
        AutoSwitch.IsToggled = CloudBackup.Auto;
        WifiSwitch.IsToggled = CloudBackup.WifiOnly;
        loading = false;
        Status.Text = CloudBackup.Status;
        ShowStores();
        _ = RefreshFreeAsync();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        CloudBackup.Changed -= OnChanged;
    }

    void OnChanged() => MainThread.BeginInvokeOnMainThread(() =>
    {
        Status.Text = CloudBackup.Status;
        ShowStores();
    });

    async Task RefreshFreeAsync()
    {
        try
        {
            var list = await CloudBackup.FreeSpaceAsync();
            foreach (var (store, free) in list) freeText[store.Slot] = free;
            MainThread.BeginInvokeOnMainThread(ShowStores);
        }
        catch { }
    }

    void ShowStores()
    {
        StoresPanel.Children.Clear();
        foreach (var s in CloudBackup.Stores)
        {
            var slot = s.Slot;
            var title = new Label { Text = s.Title, FontSize = 15, FontAttributes = FontAttributes.Bold };
            var free = new Label { Text = freeText.TryGetValue(slot, out var f) ? f : "проверяю место…", FontSize = 13, TextColor = (Color)Application.Current.Resources["MutedColor"] };
            var off = new Button { Text = "Отключить", HeightRequest = 40, FontSize = 13, HorizontalOptions = LayoutOptions.Start, Padding = new Thickness(16, 0),
                BackgroundColor = (Color)Application.Current.Resources["Surface2Color"], TextColor = (Color)Application.Current.Resources["TextColor"] };
            off.Clicked += async (o, e) => await OnDisconnect(slot, s.Title);
            var box = new VerticalStackLayout { Spacing = 6, Children = { title, free, off } };
            var card = new Border
            {
                BackgroundColor = (Color)Application.Current.Resources["SurfaceColor"],
                Stroke = Color.FromArgb("#23232F"), StrokeThickness = 1, Padding = 16,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 18 },
                Content = box
            };
            StoresPanel.Children.Add(card);
        }
    }

    async Task OnDisconnect(string slot, string title)
    {
        Haptic.Tap();
        bool yes = await DisplayAlert("Отключить диск?", "Файлы на «" + title + "» останутся нетронутыми, но приложение перестанет туда копировать. Треки, которые были только там, будут скопированы на другой подключённый диск.", "Отключить", "Отмена");
        if (!yes) return;
        CloudBackup.Remove(slot);
        freeText.Remove(slot);
        ShowStores();
    }

    async void OnAddGoogle(object sender, EventArgs e)
    {
        Haptic.Tap();
        AddGoogle.IsEnabled = false;
        try
        {
            var st = await CloudBackup.AddGoogleAsync();
            freeText.Remove(st.Slot);
            _ = RefreshFreeAsync();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        AddGoogle.IsEnabled = true;
        ShowStores();
    }

    async void OnAddYandex(object sender, EventArgs e)
    {
        Haptic.Tap();
        if (!YandexDiskStore.Configured) { Status.Text = "Яндекс Диск пока не настроен в этой версии приложения."; return; }
        AddYandex.IsEnabled = false;
        try
        {
            var st = await CloudBackup.AddYandexAsync();
            freeText.Remove(st.Slot);
            _ = RefreshFreeAsync();
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        AddYandex.IsEnabled = true;
        ShowStores();
    }

    void OnAutoToggled(object sender, ToggledEventArgs e) { if (!loading) CloudBackup.Auto = e.Value; }
    void OnWifiToggled(object sender, ToggledEventArgs e) { if (!loading) CloudBackup.WifiOnly = e.Value; }

    void OnRunNow(object sender, EventArgs e) { Haptic.Tap(); _ = CloudBackup.RunAsync(true); }
    void OnStop(object sender, EventArgs e) { Haptic.Tap(); CloudBackup.Stop(); }

    async void OnRestore(object sender, EventArgs e)
    {
        Haptic.Tap();
        if (!CloudBackup.HasStores) { Status.Text = "Сначала подключите диск."; return; }
        if (loading) return;
        loading = true;
        try
        {
            Status.Text = "Ищу треки на дисках…";
            var found = await CloudBackup.FindRestorableAsync();
            if (found.Count == 0) { Status.Text = "Новых треков на дисках не найдено."; return; }
            double mb = found.Sum(x => x.Bytes) / 1048576.0;
            bool yes = await DisplayAlert("Вернуть треки?", $"Найдено треков: {found.Count} (около {mb:0} МБ). Скачать их на этот телефон?", "Вернуть", "Не сейчас");
            if (!yes) { Status.Text = ""; return; }
            int ok = await CloudBackup.RestoreAsync(found, s => MainThread.BeginInvokeOnMainThread(() => Status.Text = s));
            Status.Text = $"Готово: возвращено треков — {ok} из {found.Count}.";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        finally { loading = false; }
    }

    async void OnBack(object sender, EventArgs e) => await Shell.Current.GoToAsync("..");
}
