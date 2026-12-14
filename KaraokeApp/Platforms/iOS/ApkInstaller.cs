namespace KaraokeApp.Audio;

/// <summary>На iOS приложение обновляется не через APK, поэтому здесь заглушка.</summary>
public static class ApkInstaller
{
    public static bool CanInstall => false;
    public static void OpenInstallSettings() { }
    public static void Install(string path) { }
}
