using KaraokeApp.Services;

namespace KaraokeApp.Pages;

/// <summary>Полноэкранное окно: «Вышло обновление» с описанием и кнопками «Позже» / «Обновить», либо «Что нового» после обновления.</summary>
public partial class UpdatePage : ContentPage
{
    Updater.Release release;
    bool busy;

    public UpdatePage()
    {
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        release = Updater.Pending;
        NotesStack.Children.Clear();
        string[] notes;
        if (release != null)
        {
            Heading.Text = "Вышло обновление";
            VersionLabel.Text = $"Версия {release.Version} · у вас {Updater.CurrentVersion}";
            notes = release.Notes
                .Replace("\r", "").Split('\n')
                .Select(l => l.Trim().TrimStart('-', '*', '•').Trim())
                .Where(l => l.Length > 0 && !l.StartsWith('#'))
                .ToArray();
            if (notes.Length == 0) notes = new[] { "Улучшения и исправления" };
        }
        else
        {
            Icon.Text = "✓";
            Heading.Text = "Приветствуем, дорогой пользователь!";
            VersionLabel.Text = $"KaraNova · версия {Updater.CurrentVersion}";
            notes = Updater.PendingNews ?? Array.Empty<string>();
            IntroLabel.IsVisible = true;
            IntroLabel.Text = "Спасибо, что вы с нами! Мы собрали всё, что умеет приложение, в одном месте. Если вам интересно им пользоваться, прочитайте, как всё работает: это займёт минуту.";
            NotesCard.MaximumHeightRequest = 380;
            NotesCaption.Text = "ЧТО НОВОГО";
            UpdateButton.IsVisible = false;
            LaterButton.Text = "Отлично";
            LaterButton.BackgroundColor = Color.FromArgb("#FF3EA5");
            LaterButton.TextColor = Color.FromArgb("#0A0A0F");
            LaterButton.BorderWidth = 0;
            Grid.SetColumnSpan(LaterButton, 2);
        }
        foreach (var n in notes)
        {
            int bar = n.IndexOf('|');
            if (bar < 0) { NotesStack.Children.Add(new Label { Text = "• " + n, FontSize = 15, LineHeight = 1.2 }); continue; }
            var box = new VerticalStackLayout { Spacing = 2, Margin = new Thickness(0, 0, 0, 8) };
            box.Children.Add(new Label { Text = n.Substring(0, bar), FontSize = 16, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#FF3EA5") });
            box.Children.Add(new Label { Text = n.Substring(bar + 1), FontSize = 14, LineHeight = 1.2 });
            NotesStack.Children.Add(box);
        }
    }

    async void OnClose(object sender, EventArgs e)
    {
        if (busy) return;
        await Shell.Current.GoToAsync("..");
    }

    async void OnUpdate(object sender, EventArgs e)
    {
        if (busy || release == null) return;
        if (!Updater.CanInstall)
        {
            await DisplayAlert("Нужно разрешение", "Разрешите приложению устанавливать обновления, затем вернитесь и нажмите «Обновить» снова.", "Открыть настройки");
            Updater.OpenInstallSettings();
            return;
        }
        busy = true;
        Buttons.IsVisible = false;
        Progress.IsVisible = StatusLabel.IsVisible = true;
        StatusLabel.Text = "Скачиваем обновление… 0%";
        try
        {
            await Updater.DownloadAndInstallAsync(release, new Progress<double>(p =>
            {
                Progress.Progress = p;
                StatusLabel.Text = $"Скачиваем обновление… {(int)(p * 100)}%";
            }));
            Progress.Progress = 1;
            StatusLabel.Text = "Подтвердите установку в открывшемся окне. После неё приложение нужно открыть заново.";
            UpdateButton.Text = "Перезапустить";
        }
        catch (Exception ex)
        {
            Progress.IsVisible = false;
            StatusLabel.Text = "Не удалось обновиться: " + ex.Message;
            Buttons.IsVisible = true;
        }
        busy = false;
    }
}
