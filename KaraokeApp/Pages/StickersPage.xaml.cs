using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class StickersPage : ContentPage
{
    public StickersPage()
    {
        InitializeComponent();
        OnSwitch.IsToggled = Stickers.On;
        Info.Text = "Выбранный герой (Астра, Акита или Зефир) — это ещё и лицо помощника Карателя: его цвета и глазки.\n\nНа iPhone 14 Pro и новее герой ещё ходит по Dynamic Island, пока открыто приложение."
                    + (Stickers.Supported ? "" : "\n\nНа этом устройстве острова нет, поэтому по острову герой не ходит, но выбрать его для Карателя можно.");
        Build();
    }

    void Build()
    {
        List.Children.Clear();
        foreach (var p in Stickers.Pets)
        {
            var pet = p;
            bool sel = Stickers.PetId == pet.Id;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitionCollection { new(70), new(GridLength.Star), new(34) }, Padding = new Thickness(0, 10), ColumnSpacing = 14 };
            row.Add(new Image { Source = "pet_" + pet.Id + ".png", WidthRequest = 62, HeightRequest = 46, Aspect = Aspect.AspectFit, VerticalOptions = LayoutOptions.Center });
            var txt = new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, Spacing = 2 };
            txt.Add(new Label { Text = pet.Name, FontSize = 19 });
            txt.Add(new Label { Text = pet.Tagline, FontSize = 14, TextColor = (Color)Application.Current.Resources["MutedColor"] });
            row.Add(txt, 1);
            var mark = new Border
            {
                WidthRequest = 30, HeightRequest = 30, StrokeThickness = sel ? 0 : 2, Stroke = Color.FromArgb("#5A5A66"),
                BackgroundColor = sel ? (Color)Application.Current.Resources["AccentColor"] : Colors.Transparent,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 15 }, VerticalOptions = LayoutOptions.Center,
                Content = sel ? new Label { Text = "✓", TextColor = Colors.White, FontAttributes = FontAttributes.Bold, FontSize = 17, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center } : null
            };
            row.Add(mark, 2);
            row.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => { Haptic.Tap(); Stickers.PetId = pet.Id; Build(); }) });
            List.Children.Add(row);
        }
    }

    void OnToggled(object s, ToggledEventArgs e) { Haptic.Tap(); Stickers.On = e.Value; }

    async void OnBack(object s, EventArgs e) { Haptic.Tap(); try { await Shell.Current.GoToAsync(".."); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }
}
