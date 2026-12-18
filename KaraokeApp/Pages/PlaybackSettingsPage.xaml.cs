using KaraokeApp.Audio;
using KaraokeApp.Services;

namespace KaraokeApp.Pages;

public partial class PlaybackSettingsPage : ContentPage
{
    bool loading = true;

    public PlaybackSettingsPage()
    {
        InitializeComponent();
        FadeSlider.SizeChanged += (_, _) => PlaceBubble();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        loading = true;
        GaplessSwitch.IsToggled = Prefs.Gapless;
        AutomixSwitch.IsToggled = Prefs.Automix;
        NonstopSwitch.IsToggled = Prefs.Nonstop;
        FadeSlider.Value = Playback.CrossfadeSeconds;
        ShowMarks();
        EqSub.Text = EqSettings.On ? "Включён: " + (EqSettings.PresetName ?? "свои настройки") : "Выключен. Настроить частоты и улучшить звучание.";
        loading = false;
        BubbleLabel.Text = SecText(Playback.CrossfadeSeconds);
    }

    void ShowMarks()
    {
        ShuffleSmartMark.IsVisible = Prefs.SmartShuffle;
        ShuffleStdMark.IsVisible = !Prefs.SmartShuffle;
        VolMark0.IsVisible = Prefs.VolumeLevel == 0;
        VolMark1.IsVisible = Prefs.VolumeLevel == 1;
        VolMark2.IsVisible = Prefs.VolumeLevel == 2;
    }

    static string SecText(int s) => s == 0 ? "Выкл." : s == 1 ? "1 секунда" : (s >= 2 && s <= 4) ? $"{s} секунды" : $"{s} секунд";

    void OnGapless(object sender, ToggledEventArgs e) { if (!loading) { Haptic.Tap(); Prefs.Gapless = e.Value; } }
    void OnAutomix(object sender, ToggledEventArgs e) { if (!loading) { Haptic.Tap(); Prefs.Automix = e.Value; } }
    void OnNonstop(object sender, ToggledEventArgs e) { if (!loading) { Haptic.Tap(); Prefs.Nonstop = e.Value; } }

    int lastFade = -1;
    void OnFadeChanged(object sender, ValueChangedEventArgs e)
    {
        int v = (int)Math.Round(e.NewValue);
        if (v == lastFade) { PlaceBubble(); return; }
        lastFade = v;
        if (loading) return;
        Playback.CrossfadeSeconds = v;
        BubbleLabel.Text = SecText(v);
        Haptic.Tap();
        PlaceBubble();
    }

    void PlaceBubble()
    {
        double w = FadeSlider.Width;
        if (w <= 0) return;
        double frac = FadeSlider.Value / 12.0;
        double x = FadeSlider.X + 14 + (w - 28) * frac - Bubble.Width / 2;
        Bubble.TranslationX = Math.Max(0, x);
    }

    async void OnFadeStart(object sender, EventArgs e) { BubbleLabel.Text = SecText((int)Math.Round(FadeSlider.Value)); PlaceBubble(); await Bubble.FadeTo(1, 120); }
    async void OnFadeEnd(object sender, EventArgs e) { await Task.Delay(500); await Bubble.FadeTo(0, 200); }

    void OnShuffleSmart(object sender, TappedEventArgs e) { Haptic.Tap(); Prefs.SmartShuffle = true; ShowMarks(); }
    void OnShuffleStd(object sender, TappedEventArgs e) { Haptic.Tap(); Prefs.SmartShuffle = false; ShowMarks(); }
    void SetVol(int v) { Haptic.Tap(); Prefs.VolumeLevel = v; ShowMarks(); Playback.Reapply(); }
    void OnVolLow(object sender, TappedEventArgs e) => SetVol(0);
    void OnVolMid(object sender, TappedEventArgs e) => SetVol(1);
    void OnVolHigh(object sender, TappedEventArgs e) => SetVol(2);

    async void OnEqualizer(object sender, TappedEventArgs e) { Haptic.Tap(); try { await Shell.Current.GoToAsync("equalizer"); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }
    async void OnBack(object sender, EventArgs e) { try { await Shell.Current.GoToAsync(".."); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }
}
