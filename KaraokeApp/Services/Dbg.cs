using System.Text;
using System.Text.RegularExpressions;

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

    static readonly Regex[] Secrets =
    {
        new(@"AIza[0-9A-Za-z_\-]{20,}", RegexOptions.Compiled),                       // ключ Google/Gemini
        new(@"\b(sk|pk|rk)-[0-9A-Za-z_\-]{16,}", RegexOptions.Compiled),
        new(@"\bgh[pousr]_[0-9A-Za-z]{20,}", RegexOptions.Compiled),                  // GitHub
        new(@"eyJ[0-9A-Za-z_\-]{8,}\.[0-9A-Za-z_\-]{8,}\.[0-9A-Za-z_\-]{8,}", RegexOptions.Compiled), // JWT/ID-токен
        new(@"(?i)\b(bearer|basic)\s+[0-9A-Za-z._~+/=\-]{12,}", RegexOptions.Compiled),
        new(@"(?i)([?&;\s""'](?:key|api_?key|apikey|token|access_token|id_token|refresh_token|code|password|pass|pwd|secret|signature|sig|auth)=)[^&\s""']+", RegexOptions.Compiled),
        new(@"(?i)((?:password|пароль|token|токен|secret|ключ|key)\s*[:=]\s*)\S{6,}", RegexOptions.Compiled),
        new(@"\b[0-9A-Fa-f]{40,}\b", RegexOptions.Compiled),                          // длинные hex-секреты
    };

    /// <summary>Вырезает из текста ключи, токены, пароли и параметры URL с секретами — в журнал и в «Скопировать всё» они попадать не должны.</summary>
    public static string Redact(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        try
        {
            for (int i = 0; i < Secrets.Length; i++)
                s = i is 5 or 6 ? Secrets[i].Replace(s, "$1***") : Secrets[i].Replace(s, "***");
            // в URL оставляем только схему/хост/путь: строка запроса может нести токены
            s = Regex.Replace(s, @"(https?://[^\s?#""'<>]+)[?#][^\s""'<>]*", "$1?…");
        }
        catch { }
        return s;
    }

    public static void Log(string tag, string msg)
    {
        try
        {
            string line = $"{DateTime.Now:dd.MM HH:mm:ss.fff} [{tag}] {Redact(msg)}";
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
                if (File.Exists(Path)) return Redact(string.Join("\n", File.ReadAllLines(Path).TakeLast(MaxLines)));
            }
            catch { }
            return Redact(string.Join("\n", Mem));
        }
    }

    public static void Clear()
    {
        lock (Gate) { Mem.Clear(); try { File.Delete(Path); } catch { } }
    }
}
