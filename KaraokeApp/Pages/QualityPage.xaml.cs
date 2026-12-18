using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class QualityPage : ContentPage
{
    public QualityPage()
    {
        InitializeComponent();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Build();
    }

    void Build()
    {
        List.Children.Clear();
        string cur = string.IsNullOrEmpty(Prefs.Quality) ? "auto" : Prefs.Quality;
        foreach (var (key, title, desc) in Prefs.Qualities)
        {
            var g = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(28) }, Padding = new Thickness(0, 12), BackgroundColor = Colors.Transparent };
            var col = new VerticalStackLayout { Spacing = 2 };
            col.Children.Add(new Label { Text = title, FontSize = 17 });
            col.Children.Add(new Label { Text = desc, FontSize = 13, TextColor = Color.FromArgb("#9A9AB0") });
            g.Add(col, 0, 0);
            if (key == cur) g.Add(new Label { Text = "✓", FontSize = 20, TextColor = Color.FromArgb("#FF3EA5"), VerticalOptions = LayoutOptions.Center }, 1, 0);
            var k = key;
            g.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(() => { Haptic.Tap(); Prefs.Quality = k; Build(); })
            });
            List.Children.Add(g);
        }
    }

    async void OnBack(object sender, EventArgs e) { try { await Shell.Current.GoToAsync(".."); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }
}
