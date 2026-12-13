namespace KaraokeApp;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        CrashLog.Install();
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();

        // Убираем подчёркивание у полей ввода на Android
        Microsoft.Maui.Handlers.EntryHandler.Mapper.AppendToMapping("NoUnderline", (handler, view) =>
        {
#if ANDROID
            handler.PlatformView.BackgroundTintList =
                Android.Content.Res.ColorStateList.ValueOf(Android.Graphics.Color.Transparent);
#endif
        });

        return builder.Build();
    }
}

public static class CrashLog
{
    static string FilePath => Path.Combine(FileSystem.AppDataDirectory, "last_crash.txt");

    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Write(e.Exception); e.SetObserved(); };
#if ANDROID
        Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser += (_, e) => Write(e.Exception);
#endif
    }

    static void Write(Exception ex)
    {
        try { if (ex != null) File.WriteAllText(FilePath, DateTime.Now + "\n" + ex); } catch { }
    }

    /// <summary>Текст последнего падения (и удаляет его), либо null.</summary>
    public static string Take()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var t = File.ReadAllText(FilePath);
            File.Delete(FilePath);
            return t;
        }
        catch { return null; }
    }
}
