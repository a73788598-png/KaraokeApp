using KaraokeApp.Services;

namespace KaraokeApp.Pages;

/// <summary>Каратель: когда озвучивать ответы, какой голос Gemini, слово «Кара» без нажатия.</summary>
public partial class KaratelSettingsPage : ContentPage
{
    static readonly Color Pink = Color.FromArgb("#FF3EA5");

    public KaratelSettingsPage()
    {
        InitializeComponent();
        Build();
    }

    static Label Head(string t) => new() { Text = t, TextColor = Colors.White, FontSize = 17, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 8, 0, 0) };
    static Label Hint(string t) => new() { Text = t, TextColor = Color.FromArgb("#9A93B5"), FontSize = 13 };

    View Row(string title, string sub, bool selected, Action tap, Action listen = null)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitionCollection(new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(34)), ColumnSpacing = 10, Padding = new Thickness(14, 12) };
        var t = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        t.Add(new Label { Text = title, TextColor = Colors.White, FontSize = 16 });
        if (!string.IsNullOrEmpty(sub)) t.Add(new Label { Text = sub, TextColor = Color.FromArgb("#9A93B5"), FontSize = 12 });
        g.Add(t, 0, 0);
        if (listen != null)
        {
            var b = new Button { Text = "▶", TextColor = Colors.White, BackgroundColor = Color.FromArgb("#2A2046"), CornerRadius = 16, WidthRequest = 36, HeightRequest = 32, Padding = 0, FontSize = 13 };
            b.Clicked += (_, _) => { Haptic.Tap(); listen(); };
            g.Add(b, 1, 0);
        }
        g.Add(new Label { Text = selected ? "✓" : "", TextColor = Pink, FontSize = 20, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center, HorizontalOptions = LayoutOptions.Center }, 2, 0);
        var card = new Border { Content = g, StrokeThickness = 1, Stroke = selected ? Pink : Color.FromArgb("#2A2046"), BackgroundColor = Color.FromArgb("#150F26"), StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(16) } };
        var tp = new TapGestureRecognizer(); tp.Tapped += (_, _) => { Haptic.Tap(); tap(); };
        card.GestureRecognizers.Add(tp);
        return card;
    }

    void Build()
    {
        Body.Children.Clear();

        Body.Add(Head("Когда Каратель говорит вслух"));
        Body.Add(Row("Когда я говорил голосом", "по умолчанию", KaratelVoice.Mode == "voice", () => { KaratelVoice.Mode = "voice"; Build(); }));
        Body.Add(Row("Всегда", "даже если я писал текстом", KaratelVoice.Mode == "always", () => { KaratelVoice.Mode = "always"; Build(); }));
        Body.Add(Row("Выключено", "только текст", KaratelVoice.Mode == "off", () => { KaratelVoice.Mode = "off"; Build(); }));

        Body.Add(Head("Голос"));
        Body.Add(Hint("Голоса Gemini. ▶ — послушать. Если Gemini недоступен, говорит запасной голос телефона."));
        foreach (var v in KaratelVoice.Voices)
        {
            var id = v.Id;
            Body.Add(Row(v.Name, null, KaratelVoice.Voice == id, () => { KaratelVoice.Voice = id; Build(); },
                () => _ = KaratelVoice.SpeakAsync("Привет! Я Каратель. Давай споём что-нибудь?", id)));
        }

        Body.Add(Head("Слово «Кара» / «Каратель»"));
        if (WakeWord.Supported)
        {
            Body.Add(Row("Отзываться на слово", KaratelVoice.Wake ? "включено: " + WakeWord.State : "выключено", KaratelVoice.Wake, () => { KaratelVoice.Wake = !KaratelVoice.Wake; Build(); }));
            Body.Add(Hint("Работает, пока приложение открыто на Главной, Чартах, Поиске или Медиатеке: скажи «Кара» (можно сразу с командой — «Кара, включи следующий») — откроется окно помощника. Слушает микрофон, поэтому включать или нет — решаешь ты. При громкой музыке слышит хуже. Может сработать случайно, если услышит похожее слово. Пока включено, на экране горит зелёный индикатор микрофона (на iPhone и на Android) — это значит, что приложение просто слушает слово «Кара»; запись не сохраняется. Если мешает — выключи переключатель выше."));
        }
        else Body.Add(Hint("На Android слово-активатор пока недоступно: открывай Карателя значком или кнопкой 🎤."));
    }

    async void OnBack(object s, EventArgs e) { Haptic.Tap(); await Shell.Current.GoToAsync(".."); }
}
