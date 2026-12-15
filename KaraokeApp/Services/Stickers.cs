namespace KaraokeApp.Services;

/// <summary>Стикерсы: питомец ходит по Dynamic Island (только iPhone 14 Pro и новее), плашка KaraNova поверх острова.</summary>
public static class Stickers
{
    public record Pet(string Id, string Name, string Tagline);

    public static readonly Pet[] Pets =
    {
        new("astra", "Астра", "Космическая кошка-мурлыка"),
        new("akita", "Акита", "Величественный хороший мальчик"),
        new("zefir", "Зефир", "Пушистое облачко на лапках"),
    };

    public static event Action Changed;

    public static bool On
    {
        get => Preferences.Get("stickers_on", true);
        set { Preferences.Set("stickers_on", value); Apply(); Changed?.Invoke(); }
    }

    public static string PetId
    {
        get => Preferences.Get("stickers_pet", "astra");
        set { Preferences.Set("stickers_pet", value); Apply(); Changed?.Invoke(); }
    }

    /// <summary>Есть ли у устройства Dynamic Island (iPhone 14 Pro и новее).</summary>
    public static bool Supported
    {
        get
        {
#if IOS
            try
            {
                var w = UIKit.UIApplication.SharedApplication.ConnectedScenes
                    .OfType<UIKit.UIWindowScene>().SelectMany(s => s.Windows).FirstOrDefault();
                return w != null && w.SafeAreaInsets.Top >= 54;
            }
            catch { return false; }
#else
            return false;
#endif
        }
    }

    /// <summary>Телефон с чёлкой (iPhone X … 14/15 без Pro): safe area сверху 44–53 pt.</summary>
    public static bool HasNotch
    {
        get
        {
#if IOS
            try
            {
                var w = UIKit.UIApplication.SharedApplication.ConnectedScenes
                    .OfType<UIKit.UIWindowScene>().SelectMany(s => s.Windows).FirstOrDefault();
                return w != null && w.SafeAreaInsets.Top >= 44 && w.SafeAreaInsets.Top < 54;
            }
            catch { return false; }
#else
            return false;
#endif
        }
    }

    public static void Apply()
    {
#if IOS
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                // Плашка-водяной знак есть всегда: на острове — за ним, на чёлке — под ней; питомец только на острове и если включён.
                // На телефонах без выреза (кнопка «Домой») — небольшая видимая плашка под строкой состояния.
                if (Supported) KaraokeApp.StickerOverlay.Show(PetId, On, false);
                else if (HasNotch) KaraokeApp.StickerOverlay.Show(PetId, false, true);
                else KaraokeApp.StickerOverlay.Show(PetId, false, false, true);
            }
            catch { }
        });
#endif
    }

    /// <summary>Какой цвет плашки выпал при этом запуске: 87% белая, 8% розовая, 5% голубая.</summary>
    public static int PickPill()
    {
        double r = Random.Shared.NextDouble();
        return r < 0.87 ? 0 : r < 0.95 ? 2 : 1;
    }
}
