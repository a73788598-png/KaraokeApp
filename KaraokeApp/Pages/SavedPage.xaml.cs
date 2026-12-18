using KaraokeApp.Models;
using KaraokeApp.Services;
using Microsoft.Maui.ApplicationModel;

namespace KaraokeApp.Pages;

/// <summary>«Сохранённые»: треки, отмеченные сердечком. Нажатие — окошко «Сделать караоке / Скачать / …».</summary>
public partial class SavedPage : ContentPage
{
    public SavedPage() { InitializeComponent(); }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Hearts.Changed -= Reload; Hearts.Changed += Reload;
        Reload();
    }

    protected override void OnDisappearing() { base.OnDisappearing(); Hearts.Changed -= Reload; }

    void Reload() => MainThread.BeginInvokeOnMainThread(() => List.ItemsSource = Hearts.Saved.ToList());

    async void OnTapped(object sender, TappedEventArgs e)
    {
        try
        {
            if (((BindableObject)sender).BindingContext is not SavedItem s) return;
            Haptic.Tap();
            var entry = Hearts.ToEntry(s);
            bool have = Library.Items.Any(t => Stats.Key(t.Title, t.Artist) == Stats.Key(s.Title, s.Artist));
            var make = have ? "Открыть караоке" : "Сделать караоке";
            var pick = await DisplayActionSheet($"{s.Title} — {s.Artist}", "Отмена", null, make, "Скачать", "Открыть карточку", "Убрать из сохранённых");
            if (pick == null || pick == "Отмена") return;
            if (pick == "Скачать")
            {
                try { await Launcher.OpenAsync(new Uri("https://www.google.com/search?q=" + Uri.EscapeDataString($"{s.Title} {s.Artist} скачать"))); } catch { }
            }
            else if (pick == "Убрать из сохранённых") Hearts.Toggle(s);
            else
            {
                AppState.ChartPick = entry; AppState.ChartPickSource = null;
                await Shell.Current.GoToAsync("chart-track");
            }
        }
        catch (Exception ex) { KaraokeApp.Services.Dbg.Log("ui", "OnTapped: " + ex.Message); }
    }

    async void OnBack(object sender, EventArgs e) { try { await Shell.Current.GoToAsync(".."); } catch (Exception ex) { KaraokeApp.Services.Dbg.Log("nav", ex.Message); } }
}
