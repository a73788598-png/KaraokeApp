using System.Text;

namespace KaraokeApp.Services;

/// <summary>
/// Журнал событий для страницы «Debug settings»: что происходит в приложении (переходы, фон, память, нагрев, Каратель, голос).
/// Хранится в файле (переживает вылет), страницу можно открыть и скопировать целиком.
/// </summary>
public static class Dbg
{
    static readonly object Gate = new();
    static readonly List<string> Mem = new();
    static string path;
    const int MaxLines = 600;
    const long MaxFile = 160_000;

    static string Path => path ??= System.IO.Path.Combine(FileSystem.AppDataDirectory, "debug.log");

    public static void Log(string tag, string msg)
    {
        try
        {
            string line = $"{DateTime.Now:dd.MM HH:mm:ss.fff} [{tag}] {msg}";
#if ANDROID
            try { Android.Util.Log.Info("KaraNova", line); } catch { }
#endif
            lock (Gate)
            {
                Mem.Add(line);
                if (Mem.Count > MaxLines) Mem.RemoveRange(0, Mem.Count - MaxLines);
                try
                {
                    var fi = new FileInfo(Path);
                    if (fi.Exists && fi.Length > MaxFile)
                    {
                        var keep = File.ReadAllLines(Path).TakeLast(300).ToList();
                        File.WriteAllLines(Path, keep);
                    }
                    File.AppendAllText(Path, line + "\n", Encoding.UTF8);
                }
                catch { }
            }
        }
        catch { }
    }

    /// <summary>Снимок состояния: версия, устройство, память, нагрев. Пишется в журнал.</summary>
    public static string Snapshot()
    {
        var sb = new StringBuilder();
        try
        {
            sb.Append($"версия {AppInfo.Current.VersionString} ({AppInfo.Current.BuildString}); {DeviceInfo.Platform} {DeviceInfo.VersionString}; {DeviceInfo.Model}");
#if IOS
            sb.Append($"; нагрев {Foundation.NSProcessInfo.ProcessInfo.ThermalState}; экономия {Foundation.NSProcessInfo.ProcessInfo.LowPowerModeEnabled}; bundle {Foundation.NSBundle.MainBundle.BundleIdentifier}");
#endif
            sb.Append($"; батарея {(int)(Battery.Default.ChargeLevel * 100)}% {Battery.Default.State}");
            sb.Append($"; сеть {Connectivity.Current.NetworkAccess}");
        }
        catch { }
        return sb.ToString();
    }

    public static string Text()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(Path)) return string.Join("\n", File.ReadAllLines(Path).TakeLast(MaxLines));
            }
            catch { }
            return string.Join("\n", Mem);
        }
    }

    public static void Clear()
    {
        lock (Gate) { Mem.Clear(); try { File.Delete(Path); } catch { } }
    }
}
