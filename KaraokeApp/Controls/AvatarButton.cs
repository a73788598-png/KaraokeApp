using KaraokeApp.Services;
using Microsoft.Maui.Controls.Shapes;

namespace KaraokeApp.Controls;

/// <summary>
/// Круглая аватарка аккаунта с неоновым свечением. Показывает первую букву почты (или силуэт, если вход не выполнен).
/// По нажатию открывает «Аккаунт». На странице аккаунта делается большой и без нажатия (IsTappable = false).
/// </summary>
public class AvatarButton : ContentView
{
    static readonly (string a, string b)[] Palette =
    {
        ("#FF2E93", "#8A3FFC"),
        ("#FF5A5F", "#FF2E93"),
        ("#8A3FFC", "#2DE2FF"),
        ("#FF8A3D", "#FF2E93"),
        ("#B04BFF", "#FF5AA8"),
        ("#2DE2FF", "#8A3FFC"),
    };

    double size = 40;
    bool tappable = true;
    readonly TapGestureRecognizer tap = new();

    /// <summary>Куда ведёт нажатие: «settings» — настройки (там карточка профиля), «account» — аккаунт.</summary>
    public string Route { get; set; } = "settings";

    public double Size { get => size; set { size = value; Build(); } }

    bool glass = true;
    /// <summary>iPhone: стеклянный ободок вокруг аватарки. Выключен в Медиатеке и Настройках (там обычная аватарка).</summary>
    public bool Glass { get => glass; set { glass = value; Build(); } }

    public bool IsTappable
    {
        get => tappable;
        set { tappable = value; ApplyTap(); }
    }

    public AvatarButton()
    {
        tap.Tapped += async (s, e) =>
        {
            try { Haptic.Tap(); await Shell.Current.GoToAsync(Route); } catch { }
        };
        HorizontalOptions = LayoutOptions.End;
        VerticalOptions = LayoutOptions.Center;
        Build();
        ApplyTap();
    }

    void OnAccountChanged() => MainThread.BeginInvokeOnMainThread(Build);

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        // отписываемся, когда элемент убран с экрана, чтобы не копились подписки
        Account.Changed -= OnAccountChanged;
        Profile.Changed -= OnAccountChanged;
        if (Handler != null) { Account.Changed += OnAccountChanged; Profile.Changed += OnAccountChanged; }
    }

    void ApplyTap()
    {
        GestureRecognizers.Remove(tap);
        if (tappable) GestureRecognizers.Add(tap);
    }

    /// <summary>Пара цветов градиента, которая всегда одинакова для одной и той же почты.</summary>
    public static (string a, string b) ColorsFor(string seed)
    {
        if (string.IsNullOrEmpty(seed)) return Palette[0];
        int h = 17;
        foreach (var ch in seed.ToLowerInvariant()) h = unchecked(h * 31 + ch);
        return Palette[Math.Abs(h % Palette.Length)];
    }

    public static string NameFrom(string email)
    {
        if (string.IsNullOrWhiteSpace(email)) return "";
        var n = email.Split('@')[0].Trim();
        return n.Length == 0 ? email : char.ToUpperInvariant(n[0]) + n.Substring(1);
    }

    void Build()
    {
        bool inn = Account.IsSignedIn;
        var (a, b) = inn ? ColorsFor(Account.Email) : ("#FF2E93", "#8A3FFC");

        var inner = new Grid();
        string shown = Profile.DisplayName;
        if (Profile.HasAvatar)
        {
            string path = Profile.AvatarPath;
            inner.Children.Add(new Image
            {
                Aspect = Aspect.AspectFill,
                Source = ImageSource.FromStream(() => new MemoryStream(File.ReadAllBytes(path))),
            });
        }
        else if (!string.IsNullOrEmpty(shown) && (inn || !string.IsNullOrWhiteSpace(Profile.Name)))
        {
            inner.Children.Add(new Label
            {
                Text = shown.Trim().Substring(0, 1).ToUpperInvariant(),
                FontSize = Math.Max(12, size * 0.44),
                FontAttributes = FontAttributes.Bold,
                TextColor = Colors.White,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
            });
        }
        else
        {
            // силуэт: голова и плечи
            double head = size * 0.26, body = size * 0.5;
            var person = new Grid { HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center, RowSpacing = size * 0.04 };
            person.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            person.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            person.Children.Add(new Border
            {
                WidthRequest = head, HeightRequest = head, StrokeThickness = 0,
                BackgroundColor = Colors.White, HorizontalOptions = LayoutOptions.Center,
                StrokeShape = new RoundRectangle { CornerRadius = (float)(head / 2) },
            });
            var torso = new Border
            {
                WidthRequest = body, HeightRequest = body * 0.5, StrokeThickness = 0,
                BackgroundColor = Colors.White, HorizontalOptions = LayoutOptions.Center,
                StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(body / 2, body / 2, body * 0.1, body * 0.1) },
            };
            Grid.SetRow(torso, 1);
            person.Children.Add(torso);
            inner.Children.Add(person);
        }

        if (DeviceInfo.Platform == DevicePlatform.iOS && glass)
        {
            // iPhone: аватарка лежит на стеклянной подложке, вокруг — светлый ободок
            double pad = Math.Max(2, size * 0.05), d = size - pad * 2;
            var disc = new Border
            {
                WidthRequest = d, HeightRequest = d,
                StrokeThickness = Math.Max(1, size * 0.03),
                Stroke = new SolidColorBrush(Color.FromArgb("#F2FFFFFF")),
                StrokeShape = new RoundRectangle { CornerRadius = (float)(d / 2) },
                Background = new LinearGradientBrush(
                    new GradientStopCollection { new GradientStop(Color.FromArgb(a), 0f), new GradientStop(Color.FromArgb(b), 1f) },
                    new Point(0, 0), new Point(1, 1)),
                Content = inner,
            };
            Content = new Border
            {
                StyleId = "glass",
                WidthRequest = size, HeightRequest = size,
                Padding = new Thickness(pad),
                StrokeThickness = 0,
                StrokeShape = new RoundRectangle { CornerRadius = (float)(size / 2) },
                BackgroundColor = Color.FromArgb("#14FFFFFF"),
                Content = disc,
            };
            SemanticProperties.SetDescription(this, inn ? "Аккаунт" : "Войти в аккаунт");
            return;
        }

        Content = new Border
        {
            WidthRequest = size,
            HeightRequest = size,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = (float)(size / 2) },
            Background = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(a), 0f),
                    new GradientStop(Color.FromArgb(b), 1f),
                },
                new Point(0, 0), new Point(1, 1)),
            Shadow = new Shadow { Brush = new SolidColorBrush(Color.FromArgb(a)), Radius = (float)(size * 0.35), Opacity = DeviceInfo.Platform == DevicePlatform.Android ? 0f : 0.45f, Offset = new Point(0, 0) },
            Content = inner,
        };
        SemanticProperties.SetDescription(this, inn ? "Аккаунт" : "Войти в аккаунт");
    }
}
