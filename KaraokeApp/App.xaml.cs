namespace KaraokeApp;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        UserAppTheme = AppTheme.Dark;
        KaraokeApp.Services.Library.Load();
        KaraokeApp.Services.CloudBackup.Init();
        KaraokeApp.Services.Library.Saved += KaraokeApp.Services.GeminiBack.StartAutoSoft;
        KaraokeApp.Services.Playback.Changed += KaraokeApp.PlaybackService.Sync;
    }

    protected override Window CreateWindow(IActivationState activationState)
    {
        // старые треки обновляются в фоне под новую версию (подпевки, подстройка текста)
        KaraokeApp.Services.Migration.StartAuto();
        KaraokeApp.Services.GeminiBack.StartAuto();
        var w = new Window(new AppShell());
        KaraokeApp.Services.Dbg.Log("app", "запуск: " + KaraokeApp.Services.Dbg.Snapshot());
#if IOS
        var crash = KaraokeApp.Services.BgJob.TakeCrash();
        if (crash != null) KaraokeApp.Services.Dbg.Log("фон", "ПРОШЛЫЙ ЗАПУСК ЗАКРЫЛСЯ ПОСРЕДИ ЗАДАЧИ. Последнее состояние: " + crash);
#endif
        w.Stopped += (_, _) => { KaraokeApp.Services.Dbg.Log("app", "Stopped (свернуто/закрыто)"); KaraokeApp.Services.Playback.SaveState(); };
        w.Deactivated += (_, _) => { KaraokeApp.Services.Dbg.Log("app", "Deactivated"); KaraokeApp.Services.Playback.SaveState(); KaraokeApp.Services.WakeWord.Pause(); };
        w.Activated += (_, _) => { KaraokeApp.Services.Dbg.Log("app", "Activated"); KaraokeApp.Services.WakeWord.Resume();
#if ANDROID
        MainThread.BeginInvokeOnMainThread(() => { try { GlobalKaratel.Install(); GlobalTabBar.Install(); GlobalMini.Install(); } catch { } });   // после перезахода активность новая — панель/мини-плеер/значок пересоздаём
#endif
    };
        w.Resumed += (_, _) => KaraokeApp.Services.Dbg.Log("app", "Resumed");
        w.Destroying += (_, _) => KaraokeApp.Services.Dbg.Log("app", "Destroying");
        MainThread.BeginInvokeOnMainThread(async () => { await Task.Delay(1200); KaraokeApp.Services.Stickers.Apply(); });
        MainThread.BeginInvokeOnMainThread(async () => { await Task.Delay(600); await KaraokeApp.Services.Playback.RestoreLastAsync(); });
        // полный бан, уже известный телефону (в т.ч. без интернета): экран сразу, не ждём
        MainThread.BeginInvokeOnMainThread(async () => { try { await Task.Delay(700); if (KaraokeApp.Services.Stats.HardBanned) KaraokeApp.Services.Stats.ShowBanPage(); } catch { } });
        // статистика/бан: отправить накопленные офлайн-события, узнать статус; если бан ещё действует — показать экран
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                await Task.Delay(2500);
                if (KaraokeApp.Services.Stats.Banned) KaraokeApp.Services.Stats.ShowBanPage();
                await KaraokeApp.Services.Stats.FlushAsync(null);
            }
            catch { }
        });
        return w;
    }
}
