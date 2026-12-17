namespace KaraokeApp;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();
#if ANDROID
        Shell.SetTabBarIsVisible(this, false);   // своя матовая панель (Controls/MatteTabBar) вместо системной
#endif
        Routing.RegisterRoute("processing", typeof(Pages.ProcessingPage));
        Routing.RegisterRoute("player", typeof(Pages.PlayerPage));
        Routing.RegisterRoute("lyrics", typeof(Pages.LyricsPage));
        Routing.RegisterRoute("edit", typeof(Pages.TrackEditPage));
        Routing.RegisterRoute("backedit", typeof(Pages.BackEditPage));
        Routing.RegisterRoute("update", typeof(Pages.UpdatePage));
        Routing.RegisterRoute("playback-settings", typeof(Pages.PlaybackSettingsPage));
        Routing.RegisterRoute("quality", typeof(Pages.QualityPage));
        Routing.RegisterRoute("equalizer", typeof(Pages.EqualizerPage));
        Routing.RegisterRoute("account", typeof(Pages.AccountPage));
        Routing.RegisterRoute("chart-track", typeof(Pages.ChartTrackPage));
        Routing.RegisterRoute("settings", typeof(Pages.SettingsPage));
        Routing.RegisterRoute("tracks", typeof(Pages.TracksPage));
        Routing.RegisterRoute("recs", typeof(Pages.RecsPage));
        Routing.RegisterRoute("stickers", typeof(Pages.StickersPage));
        Routing.RegisterRoute("backup", typeof(Pages.BackupPage));
        Routing.RegisterRoute("debug", typeof(Pages.DebugPage));
        Routing.RegisterRoute("saved", typeof(Pages.SavedPage));
        Routing.RegisterRoute("ban", typeof(Pages.BanPage));
        Routing.RegisterRoute("karatel-settings", typeof(Pages.KaratelSettingsPage));
        Navigating += (_, e) =>
        {
            try
            {
                // полный бан: уходить с экрана бана некуда
                if (Services.Stats.HardBanned && !(e.Target?.Location?.OriginalString ?? "").Contains("ban")) e.Cancel();
            }
            catch { }
        };
        Navigating += (_, e) => Services.Dbg.Log("nav", "→ " + e.Target?.Location?.OriginalString + " (" + e.Source + ")");
        Navigated += (_, e) => { Services.Dbg.Log("nav", "готово: " + e.Current?.Location?.OriginalString + " страница " + Shell.Current?.CurrentPage?.GetType().Name); UpdateTabIcons(); NativeTabs(); };
        Loaded += (_, _) => { UpdateTabIcons(); NativeTabs(); };
        Services.CloudBackup.Ask = (t, m, ok, no) => MainThread.InvokeOnMainThreadAsync(() => Shell.Current.DisplayAlert(t, m, ok, no));
        Services.CloudBackup.Tell = (t, m) => MainThread.InvokeOnMainThreadAsync(() => Shell.Current.DisplayAlert(t, m, "Понятно"));
    }

    /// <summary>iPhone: иконки, прозрачность и свайп «назад» задаём у системной панели напрямую.</summary>
    void NativeTabs()
    {
#if IOS
        Dispatcher.Dispatch(() => { IosTabs.Apply(); KeyboardDismiss.Install(); GlobalMini.Install(); GlobalKaratel.Install(); GlobalTabBar.Install(); if (GlobalTabBar.Needed) GlobalTabBar.Update(); });
        Dispatcher.StartTimer(TimeSpan.FromMilliseconds(500), () => { IosTabs.Apply(); return false; });
        Dispatcher.StartTimer(TimeSpan.FromSeconds(2), () => { Services.WakeWord.Resume(); return false; });
#elif ANDROID
        Dispatcher.Dispatch(() => { GlobalKaratel.Install(); GlobalTabBar.Install(); GlobalMini.Install(); });
#endif
    }

    /// <summary>Выбранная вкладка — закрашенная иконка (Android; на iPhone иконки задаются в IosTabs).</summary>
    void UpdateTabIcons()
    {
#if IOS
        return;
#endif
        try
        {
            var cur = CurrentItem?.CurrentItem;
            void Set(ShellContent c, string n) => c.Icon = ReferenceEquals(cur, c) ? n + "_fill.png" : n + ".png";
            Set(TabHome, "i_home"); Set(TabCharts, "i_charts"); Set(TabSearch, "i_search"); Set(TabLibrary, "i_library");
        }
        catch { }
    }
}
