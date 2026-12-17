using KaraokeApp.Services;

namespace KaraokeApp.Pages;

/// <summary>Окно ассистента «Каратель»: чат, быстрые подсказки, выполнение команд из белого списка.</summary>
public partial class KaratelPage : ContentPage
{
    static bool open;
    bool busy;
    Label typing;

    /// <summary>Открыть окно ассистента (из пузыря или Настроек).</summary>
    public static async Task ShowAsync()
    {
        if (open) return;
        open = true;
        try { Haptic.Tap(); await Shell.Current.Navigation.PushModalAsync(new KaratelPage()); }
        catch { open = false; }
    }

    public KaratelPage()
    {
        InitializeComponent();
        if (Karatel.History.Count == 0)
            AddBubble("Привет! Я Каратель 😎 Найду трек, включу или переключу, открою нужный раздел, объясню, как тут всё устроено, и просто поболтаю. Что делаем?", false);
        else
            foreach (var m in Karatel.History) AddBubble(m.Text, m.Role == "user");
        foreach (var c in new[] { "Найди популярный трек", "Что нового в приложении?", "Как сделать резервную копию?", "Включи следующий" })
        {
            var b = new Button { Text = c, FontSize = 13, TextColor = Colors.White, BackgroundColor = Color.FromArgb("#241B3D"), CornerRadius = 16, Padding = new Thickness(14, 0), HeightRequest = 34 };
            var cc = c;
            b.Clicked += (_, _) => { Haptic.Tap(); _ = SendAsync(cc); };
            Chips.Add(b);
        }
    }

    protected override void OnDisappearing() { base.OnDisappearing(); }

    void AddBubble(string text, bool mine)
    {
        var lbl = new Label { Text = text, TextColor = Colors.White, FontSize = 15 };
        var b = new Border
        {
            Content = lbl,
            Padding = new Thickness(14, 10),
            StrokeThickness = 0,
            BackgroundColor = mine ? Color.FromArgb("#B0338A") : Color.FromArgb("#1F1838"),
            HorizontalOptions = mine ? LayoutOptions.End : LayoutOptions.Start,
            MaximumWidthRequest = 300,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(18) }
        };
        Chat.Add(b);
        _ = ScrollDown();
    }

    async Task ScrollDown()
    {
        await Task.Delay(60);
        try { await Scroll.ScrollToAsync(0, Math.Max(0, Chat.Height), false); } catch { }
    }

    void OnSend(object sender, EventArgs e) => _ = SendAsync(Input.Text);

    async Task SendAsync(string text)
    {
        text = (text ?? "").Trim();
        if (busy || text.Length == 0) return;
        busy = true;
        Input.Text = "";
        AddBubble(text, true);
        typing = new Label { Text = "Каратель печатает…", TextColor = Color.FromArgb("#9A93B5"), FontSize = 13 };
        Chat.Add(typing);
        _ = ScrollDown();
        var ans = await Karatel.AskAsync(text);
        Chat.Remove(typing);
        AddBubble(ans.Reply, false);
        busy = false;
        if (ans.Actions.Count > 0)
        {
            await Task.Delay(600);
            await CloseAsync();
            await Karatel.RunAsync(ans.Actions);
        }
    }

    async void OnMic(object sender, EventArgs e)
    {
        Haptic.Tap();
        if (VoiceInput.Listening) { VoiceInput.Stop(); return; }
        if (busy) return;
        MicBtn.BackgroundColor = Color.FromArgb("#FF3EA5"); MicBtn.Text = "■";
        Input.Placeholder = "Слушаю… говори";
        string said = await VoiceInput.ListenAsync(t => Input.Text = t);
        MicBtn.BackgroundColor = Color.FromArgb("#2A2046"); MicBtn.Text = "🎤";
        Input.Placeholder = "Напиши Карателю…";
        if (!string.IsNullOrWhiteSpace(said)) await SendAsync(said);
        else { Input.Text = ""; AddBubble("Не расслышал. Нажми 🎤 и скажи ещё раз (или проверь доступ к микрофону в настройках телефона).", false); }
    }

    async Task CloseAsync()
    {
        VoiceInput.Stop();
        open = false;
        try { await Navigation.PopModalAsync(); } catch { }
    }

    async void OnClose(object sender, EventArgs e) { Haptic.Tap(); await CloseAsync(); }
    protected override bool OnBackButtonPressed() { _ = CloseAsync(); return true; }
}
