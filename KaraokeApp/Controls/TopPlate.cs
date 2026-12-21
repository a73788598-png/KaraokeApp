using Microsoft.Maui.Controls.Shapes;
namespace KaraokeApp.Controls;

/// <summary>iOS: стеклянная подложка под закреплённой шапкой — уходит вверх за край экрана (без щелей), снизу скруглена. Контент уходит под неё (рядом работает затухание TopFade).</summary>
static class TopPlate
{
    public static void Add(Grid parent, View first, View bottom)
    {
#if IOS
        try
        {
            foreach (var ch in parent.Children) if (ch is Border bb && bb.AutomationId == "TopPlate") return;
            var plate = new Border
            {
                StyleId = "glass", AutomationId = "TopPlate", InputTransparent = true, VerticalOptions = LayoutOptions.Start,
                BackgroundColor = Colors.Transparent, Stroke = Colors.Transparent,
                StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(24) }
            };
            int idx = parent.Children.IndexOf(first);
            if (idx < 0) idx = parent.Children.Count;
            parent.Children.Insert(idx, plate);
            Grid.SetRowSpan(plate, Math.Max(1, parent.RowDefinitions.Count));
            void Upd()
            {
                try
                {
                    var pt = parent.Padding.Top;
                    double b = bottom.Y + bottom.Height + 8;
                    if (bottom.Height <= 0) return;
                    plate.Margin = new Thickness(0, -300 - pt, 0, 0);
                    plate.HeightRequest = b + 300;
                }
                catch { }
            }
            bottom.SizeChanged += (s, e) => Upd();
            parent.SizeChanged += (s, e) => Upd();
            Upd();
        }
        catch { }
#endif
    }
}
