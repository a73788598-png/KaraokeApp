namespace KaraokeApp.Audio;

/// <summary>Настройки эквалайзера: 6 полос, по умолчанию выключен.</summary>
public static class EqSettings
{
    public static readonly float[] Freqs = { 60, 150, 400, 1000, 2400, 15000 };
    public static readonly string[] FreqNames = { "60 Hz", "150 Hz", "400 Hz", "1 kHz", "2,4 kHz", "15 kHz" };
    public const float MaxDb = 12;
    public static int Version { get; private set; }

    public static readonly (string name, float[] g)[] Presets =
    {
        ("Акустическая музыка", new float[] { 4, 3, 1, 1, 3, 2 }),
        ("Усиление басов", new float[] { 7, 5, 2, 0, 0, 0 }),
        ("Ослабление басов", new float[] { -7, -5, -2, 0, 0, 0 }),
        ("Классика", new float[] { 3, 2, -1, -1, 1, 3 }),
        ("Dance", new float[] { 6, 4, 1, 0, 3, 4 }),
        ("Глубокое звучание", new float[] { 5, 4, 2, -1, -2, -3 }),
        ("Электроника", new float[] { 5, 4, 0, -3, 2, 5 }),
        ("Без изменений", new float[] { 0, 0, 0, 0, 0, 0 }),
        ("Хип-хоп", new float[] { 5, 4, 1, 3, -1, 2 }),
        ("Джаз", new float[] { 3, 2, 1, 2, -1, 3 }),
        ("Латино", new float[] { 3, 1, 0, 0, 2, 4 }),
        ("Лаундж", new float[] { -3, -1, 2, 4, 2, -1 }),
        ("Фортепиано", new float[] { 2, 0, 2, 3, 3, 4 }),
        ("Поп", new float[] { -1, 2, 4, 4, 1, -2 }),
        ("R&B", new float[] { 5, 7, 2, -2, 3, 3 }),
        ("Рок", new float[] { 5, 3, -1, -2, 2, 4 }),
        ("Маленькие динамики", new float[] { 4, 5, 4, 2, 0, -2 }),
        ("Речь", new float[] { -4, -2, 2, 4, 3, -2 }),
        ("Усиление высоких частот", new float[] { 0, 0, 0, 1, 4, 6 }),
        ("Ослабление высоких частот", new float[] { 0, 0, 0, -1, -4, -6 }),
        ("Усиление вокала", new float[] { -2, -1, 1, 4, 3, 1 }),
        ("Громкость", new float[] { 6, 4, 0, 0, 2, 5 }),
    };

    public static bool On
    {
        get => Preferences.Get("eq_on", false);
        set { Preferences.Set("eq_on", value); Version++; }
    }

    public static float[] Gains
    {
        get
        {
            var g = new float[6];
            try
            {
                var s = Preferences.Get("eq_gains", "");
                var parts = s.Split(',', StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < 6 && i < parts.Length; i++)
                {
                    float v = float.Parse(parts[i], System.Globalization.CultureInfo.InvariantCulture);
                    g[i] = float.IsFinite(v) ? Math.Clamp(v, -MaxDb, MaxDb) : 0f; // битая настройка не должна «взрывать» фильтр
                }
            }
            catch { }
            return g;
        }
        set
        {
            Preferences.Set("eq_gains", string.Join(",", value.Select(v => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture))));
            Version++;
        }
    }

    public static string PresetName
    {
        get
        {
            var g = Gains;
            foreach (var (n, p) in Presets)
                if (Enumerable.Range(0, 6).All(i => Math.Abs(p[i] - g[i]) < 0.3f)) return n;
            return null;
        }
    }
}

/// <summary>Шесть пиковых фильтров (biquad) для стерео, один экземпляр на плеер.</summary>
public sealed class EqFilter
{
    const int Bands = 6;
    const float Rate = 44100f;
    int version = -1;
    bool active;
    readonly float[] b0 = new float[Bands], b1 = new float[Bands], b2 = new float[Bands], a1 = new float[Bands], a2 = new float[Bands];
    readonly float[,] z1 = new float[Bands, 2], z2 = new float[Bands, 2];

    void Update()
    {
        version = EqSettings.Version;
        var g = EqSettings.Gains;
        bool on = EqSettings.On;
        active = on && g.Any(v => Math.Abs(v) > 0.05f);
        for (int i = 0; i < Bands; i++)
        {
            double A = Math.Pow(10, g[i] / 40.0);
            double w0 = 2 * Math.PI * EqSettings.Freqs[i] / Rate;
            double alpha = Math.Sin(w0) / (2 * 1.0);
            double cos = Math.Cos(w0);
            double a0 = 1 + alpha / A;
            b0[i] = (float)((1 + alpha * A) / a0);
            b1[i] = (float)(-2 * cos / a0);
            b2[i] = (float)((1 - alpha * A) / a0);
            a1[i] = (float)(-2 * cos / a0);
            a2[i] = (float)((1 - alpha / A) / a0);
        }
    }

    /// <summary>mix — чередующиеся L/R, frames кадров.</summary>
    public void Process(short[] mix, int frames)
    {
        if (version != EqSettings.Version) Update();
        if (!active) return;
        if (mix == null) return;
        if (frames > mix.Length / 2) frames = mix.Length / 2;
        for (int f = 0; f < frames; f++)
        {
            for (int ch = 0; ch < 2; ch++)
            {
                float x = mix[f * 2 + ch];
                for (int b = 0; b < Bands; b++)
                {
                    float y = b0[b] * x + z1[b, ch];
                    z1[b, ch] = b1[b] * x - a1[b] * y + z2[b, ch];
                    z2[b, ch] = b2[b] * x - a2[b] * y;
                    x = y;
                }
                if (float.IsNaN(x))
                {
                    // фильтр «захлебнулся» — сбрасываем состояние, чтобы не было вечной тишины
                    x = 0;
                    Array.Clear(z1); Array.Clear(z2);
                }
                if (x > 32767f) x = 32767f; else if (x < -32768f) x = -32768f;
                mix[f * 2 + ch] = (short)x;
            }
        }
    }
}
