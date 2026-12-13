namespace KaraokeApp.Services;

/// <summary>Настройки приложения (Воспроизведение, Качество).</summary>
public static class Prefs
{
    /// <summary>Без пауз между треками.</summary>
    public static bool Gapless { get => Preferences.Get("gapless", true); set => Preferences.Set("gapless", value); }
    /// <summary>Автомикс: плавные переходы между треками.</summary>
    public static bool Automix { get => Preferences.Get("automix", true); set => Preferences.Set("automix", value); }
    /// <summary>Музыка нон-стоп: когда очередь кончилась, включить другой трек из библиотеки.</summary>
    public static bool Nonstop { get => Preferences.Get("nonstop", false); set => Preferences.Set("nonstop", value); }
    /// <summary>true — «с меньшим количеством повторов», false — «стандартное».</summary>
    public static bool SmartShuffle { get => Preferences.Get("smart_shuffle", true); set => Preferences.Set("smart_shuffle", value); }
    /// <summary>0 — низкая, 1 — обычная, 2 — высокая.</summary>
    public static int VolumeLevel { get => Preferences.Get("volume_level", 2); set => Preferences.Set("volume_level", Math.Clamp(value, 0, 2)); }
    public static double MasterGain => VolumeLevel switch { 0 => 0.5, 1 => 0.75, _ => 1.0 };

    /// <summary>"" — ещё не выбрано, auto / low / mid / high.</summary>
    public static string Quality { get => Preferences.Get("quality", ""); set => Preferences.Set("quality", value ?? ""); }
    /// <summary>Сколько заняла каждая нейросеть в последней обработке (для настройки скорости).</summary>
    public static string LastPerf { get => Preferences.Get("last_perf", ""); set => Preferences.Set("last_perf", value ?? ""); }
    public static bool QualityChosen => Quality != "";

    public static readonly (string key, string title, string desc)[] Qualities =
    {
        ("auto", "Авто", "Нейросети, если скачаны или есть Wi-Fi, иначе быстрый режим"),
        ("low", "Низкое", "Быстрый режим: несколько секунд, без интернета. Звук попроще, подпевок нет"),
        ("mid", "Обычное", "Две нейросети: голос и подпевки. Около 5–12 минут на трек"),
        ("high", "Высокое", "Три нейросети: ещё и чистая музыка. Около 8–20 минут на трек"),
    };

    /// <summary>Какой режим обработки выйдет из выбранного качества.</summary>
    public static string ResolveMode()
    {
        switch (Quality)
        {
            case "low": return "fast";
            case "mid":
            case "high": return "neural";
            case "auto":
                if (ModelManager.AllReady) return "neural";
                try { if (Connectivity.Current.ConnectionProfiles.Contains(ConnectionProfile.WiFi)) return "neural"; } catch { }
                return "fast";
            default: return AppState.SeparationMode;
        }
    }

    /// <summary>Лёгкая нейросетевая обработка: без отдельной сети для чистой музыки.</summary>
    /// <summary>Первый результат — быстро (две нейросети); «Высокое» потом доделывается фоном третьей.</summary>
    public static bool LightNeural => Quality == "mid" || Quality == "high";
}
